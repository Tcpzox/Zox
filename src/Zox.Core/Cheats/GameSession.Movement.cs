using Zox.Core.Logging;
using Zox.Core.Memory;

namespace Zox.Core.Cheats;

public sealed partial class GameSession : IDisposable
{
    // ---------------------------------------------------------- movement

    // The pre-write values live with the Humanoid they came from: a respawn
    // gives you a new one with the game's own numbers already in it, and putting
    // the old character's speed back into the new one would be a bug of its own.
    private long _movementCachedFor;
    private float _originalWalkSpeed;
    private float _originalJumpPower;
    private long _walkCheckOffset;
    private long _jumpCheckOffset;

    /// <summary>Which mirror fields were resolved for the current character, for
    /// the log. "no mirror" is the line that explains a kick.</summary>
    public string MovementNote { get; private set; } = "";

    /// <summary>The speed the client is actually using right now, for the log:
    /// a game script that overwrites WalkSpeed every frame shows up here as the
    /// game's number instead of ours.</summary>
    public float CurrentWalkSpeed => LocalHumanoid() == 0
        ? 0f
        : _reader.ReadFloat(LocalHumanoid() + Offsets.HumanoidWalkSpeed);

    public float CurrentJumpPower => LocalHumanoid() == 0
        ? 0f
        : _reader.ReadFloat(LocalHumanoid() + Offsets.HumanoidJumpPower);

    /// <summary>
    /// The local Humanoid, resolved on demand when the ESP/aim read pass has
    /// not run. With only Walk speed, Jump or Noclip enabled that pass never
    /// ran, so the cached address was 0 and every write quietly did nothing.
    /// </summary>
    private long LocalHumanoid()
    {
        // The cached address can outlive the character (respawn, teleport): the
        // old code trusted it blindly, so every write went to a dead Humanoid
        // and movement worked "sometimes". Verify the class before using it,
        // and prefer the camera's subject, which always names the live Humanoid.
        if (LocalHumanoidAddress != 0 && IsHumanoid(LocalHumanoidAddress))
            return LocalHumanoidAddress;

        long subject = CameraSubjectAddress;
        if (subject != 0 && IsHumanoid(subject))
            return subject;

        long local = _localPlayer;
        if (local == 0)
            return 0;

        long model = _reader.ReadInt64(local + Offsets.PlayerModelInstance);
        if (model is <= 0 or > 0x7FFF_FFFF_FFFF)
            model = FindCharacterModel(local);
        if (model is <= 0 or > 0x7FFF_FFFF_FFFF)
            return 0;

        var instance = new RbxInstance(model, _reader, Offsets);
        var humanoid = instance.FindFirstChildByClass("Humanoid")
                       ?? instance.FindFirstChild("Humanoid");
        return humanoid?.Address ?? 0;
    }

    private bool IsHumanoid(long address) =>
        address is > 0 and < 0x7FFF_FFFF_FFFF &&
        string.Equals(new RbxInstance(address, _reader, Offsets).ClassName,
            "Humanoid", StringComparison.Ordinal);

    public bool TrySetWalkSpeed(float studsPerSecond)
    {
        long humanoid = LocalHumanoid();
        if (humanoid == 0 || Offsets.HumanoidWalkSpeed <= 0)
            return false;

        CacheMovement(humanoid);
        float value = Math.Clamp(studsPerSecond, 8f, 64f);

        bool ok = ProcessGameReader.WriteFloat(_reader,
            humanoid + Offsets.HumanoidWalkSpeed, value);

        // BOTH COPIES OR NONE. The client compares its own copy against
        // WalkSpeed and kicks when they disagree; writing only the first is the
        // bug that produced "unexpected client behaviour" on join.
        if (_walkCheckOffset > 0)
            ok &= ProcessGameReader.WriteFloat(_reader, humanoid + _walkCheckOffset, value);

        return ok;
    }

    public bool RestoreWalkSpeed()
    {
        long humanoid = LocalHumanoid();
        bool sameCharacter = humanoid != 0 && _movementCachedFor == humanoid;

        if (!sameCharacter)
        {
            _movementCachedFor = 0;
            return false;
        }

        bool ok = float.IsFinite(_originalWalkSpeed) && _originalWalkSpeed > 0f &&
                  ProcessGameReader.WriteFloat(_reader,
                      humanoid + Offsets.HumanoidWalkSpeed, _originalWalkSpeed);

        if (_walkCheckOffset > 0)
            ok &= ProcessGameReader.WriteFloat(_reader,
                humanoid + _walkCheckOffset, _originalWalkSpeed);

        return ok;
    }

    // ---- noclip -------------------------------------------------------

    /// <summary>The CanCollide byte each part had before noclip touched it,
    /// keyed by field address, so switching noclip off restores the game's
    /// own value instead of assuming every part collides.</summary>
    private readonly Dictionary<long, byte> _originalCollide = new();

    /// <summary>Whether the loaded table can find Primitive.Flags.</summary>
    public bool CanNoClip => Offsets.PrimitiveFlags > 0;

    /// <summary>
    /// Clear the CanCollide bit in every part's Primitive.Flags byte. On, the
    /// parts stop colliding and you walk through walls; off, each part gets the
    /// byte it had before.
    ///
    /// THIS IS THE FIX FOR "noclip does nothing". The first version looked for a
    /// "BasePart.CanCollide" OFFSET, which no dump carries: CanCollide is one bit
    /// of Primitive.Flags, and the dump spells it "PrimitiveFlags.CanCollide"
    /// with the value 8. Reading that number as an offset put the write 8 bytes
    /// into the part and nothing happened.
    /// </summary>
    public bool TrySetNoClip(bool enabled)
    {
        long flagsOffset = Offsets.PrimitiveFlags;
        if (flagsOffset <= 0)
            return false;

        byte bit = Offsets.PrimitiveCanCollideBit;

        // Do not depend on the ESP/aim read pass: when ONLY noclip is switched
        // on, ReadPlayers never runs, _lastPlayers is empty, and noclip stood
        // at "no local character parts" forever. The character is reachable
        // straight from the local Player, so resolve it here when the cache
        // has nothing.
        var parts = LocalCharacterPrimitives();
        if (parts.Count == 0)
            return false;

        bool wrote = false;
        foreach (var (_, primitive) in parts)
        {
            if (primitive == 0)
                continue;

            long field = primitive + flagsOffset;
            if (!_originalCollide.TryGetValue(field, out byte original))
            {
                var buffer = new byte[1];
                if (!_reader.ReadBytes(field, buffer, 1))
                    continue;
                original = buffer[0];
                _originalCollide[field] = original;
            }

            byte value = enabled ? (byte)(original & ~bit) : original;
            if (!_reader.WriteBytes(field, [value]))
                continue;

            // Read back: a write that did not land (or a wrong flags offset)
            // must not be reported as "noclip on".
            var check = new byte[1];
            if (_reader.ReadBytes(field, check, 1) && check[0] == value)
                wrote = true;
        }

        // Drop saved bytes for parts that no longer exist (respawns), so the
        // dictionary does not grow for the life of the session.
        if (enabled && _originalCollide.Count > parts.Count * 2)
        {
            var live = parts.Select(p => p.Primitive + flagsOffset).ToHashSet();
            foreach (long key in _originalCollide.Keys.Where(k => !live.Contains(k)).ToList())
                _originalCollide.Remove(key);
        }

        return wrote;
    }

    /// <summary>
    /// The local character's part primitives, from the ESP cache when it has
    /// them and straight from the object tree otherwise (so noclip works with
    /// every other Unfair feature off).
    /// </summary>
    private List<(string Name, long Primitive)> LocalCharacterPrimitives()
    {
        var list = new List<(string Name, long Primitive)>();

        foreach (var player in _lastPlayers)
        {
            if (player.Address != _localPlayer)
                continue;

            foreach (var part in player.Parts)
            {
                if (part.Primitive != 0)
                    list.Add((part.Name, part.Primitive));
            }
            if (list.Count > 0)
                return list;
        }

        long local = _localPlayer;
        long model = 0;
        if (local != 0)
        {
            model = _reader.ReadInt64(local + Offsets.PlayerModelInstance);
            if (model is <= 0 or > 0x7FFF_FFFF_FFFF)
                model = FindCharacterModel(local);
        }

        // _localPlayer can be stale/zero while the camera already names the
        // local Humanoid. Find the Player whose character owns that Humanoid.
        if ((model is <= 0 or > 0x7FFF_FFFF_FFFF) && _players != 0)
        {
            long subject = CameraSubjectAddress;
            if (subject != 0)
            {
                foreach (var player in new RbxInstance(_players, _reader, Offsets).GetChildren())
                {
                    if (player.ClassName is not ("Player" or "Unknown"))
                        continue;
                    long candidate = _reader.ReadInt64(player.Address + Offsets.PlayerModelInstance);
                    if (candidate is <= 0 or > 0x7FFF_FFFF_FFFF)
                        candidate = FindCharacterModel(player.Address);
                    if (candidate is <= 0 or > 0x7FFF_FFFF_FFFF)
                        continue;
                    var h = new RbxInstance(candidate, _reader, Offsets)
                        .FindFirstChildByClass("Humanoid");
                    if (h?.Address == subject)
                    {
                        model = candidate;
                        break;
                    }
                }
            }
        }

        if (model is <= 0 or > 0x7FFF_FFFF_FFFF)
            return list;

        var queue = new Queue<RbxInstance>();
        queue.Enqueue(new RbxInstance(model, _reader, Offsets));
        var seen = new HashSet<string>(StringComparer.Ordinal);
        int visited = 0;
        while (queue.Count > 0 && visited < 512)
        {
            var node = queue.Dequeue();
            visited++;
            foreach (var child in node.GetChildren())
            {
                queue.Enqueue(child);
                long primitive = child.Primitive;
                if (primitive == 0)
                    continue;
                string name = child.Name;
                if (!RigParts.Contains(name) || !seen.Add(name))
                    continue;
                list.Add((name, primitive));
            }
        }

        return list;
    }

    public bool TrySetJumpPower(float power)
    {
        long humanoid = LocalHumanoid();
        if (humanoid == 0 || Offsets.HumanoidJumpPower <= 0)
            return false;

        CacheMovement(humanoid);
        float value = Math.Clamp(power, 40f, 120f);

        bool ok = ProcessGameReader.WriteFloat(_reader,
            humanoid + Offsets.HumanoidJumpPower, value);

        if (_jumpCheckOffset > 0)
            ok &= ProcessGameReader.WriteFloat(_reader, humanoid + _jumpCheckOffset, value);

        return ok;
    }

    public bool RestoreJumpPower()
    {
        long humanoid = LocalHumanoid();
        bool sameCharacter = humanoid != 0 && _movementCachedFor == humanoid;

        if (!sameCharacter)
        {
            _movementCachedFor = 0;
            return false;
        }

        bool ok = float.IsFinite(_originalJumpPower) && _originalJumpPower > 0f &&
                  ProcessGameReader.WriteFloat(_reader,
                      humanoid + Offsets.HumanoidJumpPower, _originalJumpPower);

        if (_jumpCheckOffset > 0)
            ok &= ProcessGameReader.WriteFloat(_reader,
                humanoid + _jumpCheckOffset, _originalJumpPower);

        return ok;
    }

    // ---- fly ----------------------------------------------------------

    /// <summary>Whether the loaded table can place the root part's position.</summary>
    public bool CanFly => Offsets.PrimitivePosition > 0;

    /// <summary>
    /// Move the local character's root part by <paramref name="direction"/> *
    /// <paramref name="speed"/> * <paramref name="dt"/> and zero its velocity.
    /// Called every worker tick while Fly is on, so the character hovers when
    /// no key is pressed and gravity never gets a frame to pull it down.
    /// </summary>
    public bool TryFly(Vec3 direction, float speed, float dt)
    {
        if (Offsets.PrimitivePosition <= 0 || !float.IsFinite(speed) || !float.IsFinite(dt) || dt <= 0f)
            return false;

        long primitive = LocalRootPrimitive();
        if (primitive == 0)
            return false;

        var position = ProcessGameReader.ReadVec3(_reader, primitive + Offsets.PrimitivePosition);
        if (!position.IsFinite || position.IsZero)
            return false;

        dt = Math.Clamp(dt, 0.001f, 0.05f);
        float length = MathF.Sqrt(direction.X * direction.X + direction.Y * direction.Y +
                                  direction.Z * direction.Z);
        if (length > 1f)
            direction = new Vec3(direction.X / length, direction.Y / length, direction.Z / length);

        var next = new Vec3(position.X + direction.X * speed * dt,
                            position.Y + direction.Y * speed * dt,
                            position.Z + direction.Z * speed * dt);

        bool ok = ProcessGameReader.WriteVec3(_reader, primitive + Offsets.PrimitivePosition, next);
        if (Offsets.PrimitiveVelocity > 0)
            ok &= ProcessGameReader.WriteVec3(_reader, primitive + Offsets.PrimitiveVelocity, Vec3.Zero);
        return ok;
    }

    private long LocalRootPrimitive()
    {
        foreach (var (name, primitive) in LocalCharacterPrimitives())
            if (name == "HumanoidRootPart" && primitive != 0)
                return primitive;

        long humanoid = LocalHumanoid();
        if (humanoid == 0 || Offsets.HumanoidRootPart <= 0)
            return 0;

        long part = _reader.ReadInt64(humanoid + Offsets.HumanoidRootPart);
        if (part is <= 0 or > 0x7FFF_FFFF_FFFF)
            return 0;

        return new RbxInstance(part, _reader, Offsets).Primitive;
    }

    private void CacheMovement(long humanoid)
    {
        if (_movementCachedFor == humanoid)
            return;

        _movementCachedFor = humanoid;
        _originalWalkSpeed = _reader.ReadFloat(humanoid + Offsets.HumanoidWalkSpeed);
        _originalJumpPower = _reader.ReadFloat(humanoid + Offsets.HumanoidJumpPower);

        // The walk-speed mirror is named by the dump; the jump one is not, so it
        // is looked for by value and only accepted when exactly one field holds
        // the same number. A guess here would write a new speed into an unrelated
        // field, which is worse than not writing it at all.
        // Trust the dump's walk mirror only when it actually holds the walk
        // speed; otherwise find the field by value like the jump mirror.
        _walkCheckOffset = 0;
        long tableWalkCheck = Offsets.HumanoidWalkSpeedCheck;
        if (tableWalkCheck > 0 &&
            MathF.Abs(_reader.ReadFloat(humanoid + tableWalkCheck) - _originalWalkSpeed) < 0.001f)
            _walkCheckOffset = tableWalkCheck;
        else if (float.IsFinite(_originalWalkSpeed) && _originalWalkSpeed > 0f)
            _walkCheckOffset = FindUniqueMirror(humanoid, _originalWalkSpeed,
                Offsets.HumanoidWalkSpeed);

        _jumpCheckOffset = FindUniqueMirror(humanoid, _originalJumpPower,
            Offsets.HumanoidJumpPower);

        MovementNote = $"walk speed mirror +{_walkCheckOffset}, " +
                       (_jumpCheckOffset > 0
                           ? $"jump mirror +{_jumpCheckOffset}"
                           : "no jump mirror found");
    }

    /// <summary>The one other field holding <paramref name="value"/>, or 0 when
    /// there is none or more than one — ambiguity is not evidence.</summary>
    private long FindUniqueMirror(long humanoid, float value, long primary)
    {
        if (!float.IsFinite(value) || value <= 0f)
            return 0;

        long found = 0;
        for (long offset = 0; offset <= 0x1000; offset += 4)
        {
            if (offset == primary)
                continue;

            float field = _reader.ReadFloat(humanoid + offset);
            if (MathF.Abs(field - value) > 0.001f)
                continue;

            if (found != 0)
                return 0;

            found = offset;
        }

        return found;
    }

    // -------------------------------------------------------- fullbright

    /// <summary>Whether the loaded table can address the Lighting fields this
    /// feature writes. No shipped fallback: a table without them reports
    /// unavailable instead of writing into a guessed offset.</summary>
    public bool CanFullbright =>
        Offsets.LightingBrightness > 0 &&
        Offsets.LightingAmbient > 0 &&
        Offsets.LightingOutdoorAmbient > 0 &&
        Offsets.LightingFogEnd > 0;

    private long LightingAddress()
    {
        if (_lighting != 0 && IsClass(_lighting, "Lighting"))
            return _lighting;
        if (_dataModel == 0)
            return 0;

        var dm = new RbxInstance(_dataModel, _reader, Offsets);
        var lighting = dm.FindFirstChildByClass("Lighting") ?? dm.FindFirstChild("Lighting");
        _lighting = lighting?.Address ?? 0;
        return _lighting;
    }

    private bool IsClass(long address, string className) =>
        address is > 0 and < 0x7FFF_FFFF_FFFF &&
        string.Equals(new RbxInstance(address, _reader, Offsets).ClassName,
            className, StringComparison.Ordinal);

    /// <summary>
    /// Fullbright: save the Lighting service's own brightness, ambient colours,
    /// fog end and shadow flag once, then write a bright, fogless, shadowless
    /// set. Off restores exactly what was saved. Returns false when the table
    /// lacks the Lighting fields or no Lighting service is readable.
    /// </summary>
    public bool TrySetFullbright(bool enabled)
    {
        if (!CanFullbright)
            return false;
        if (enabled && !IsGameDataModel)
            return false;

        long lighting = LightingAddress();
        if (lighting == 0)
            return false;

        if (!_fullbrightCached || _fullbrightCachedFor != lighting)
        {
            float brightness = _reader.ReadFloat(lighting + Offsets.LightingBrightness);
            var ambient = ProcessGameReader.ReadVec3(_reader, lighting + Offsets.LightingAmbient);
            var outdoor = ProcessGameReader.ReadVec3(_reader,
                lighting + Offsets.LightingOutdoorAmbient);
            float fogEnd = _reader.ReadFloat(lighting + Offsets.LightingFogEnd);

            if (!float.IsFinite(brightness) || !ambient.IsFinite ||
                !outdoor.IsFinite || !float.IsFinite(fogEnd))
                return false;

            _originalBrightness = brightness;
            _originalAmbient = ambient;
            _originalOutdoorAmbient = outdoor;
            _originalFogEnd = fogEnd;

            _originalFogStartCached = false;
            if (Offsets.LightingFogStart > 0)
            {
                float fogStart = _reader.ReadFloat(lighting + Offsets.LightingFogStart);
                if (float.IsFinite(fogStart))
                {
                    _originalFogStart = fogStart;
                    _originalFogStartCached = true;
                }
            }

            _originalColorShiftTopCached = CacheColor(lighting, Offsets.LightingColorShiftTop,
                out _originalColorShiftTop);
            _originalColorShiftBottomCached = CacheColor(lighting, Offsets.LightingColorShiftBottom,
                out _originalColorShiftBottom);
            _originalGradientTopCached = CacheColor(lighting, Offsets.LightingGradientTop,
                out _originalGradientTop);
            _originalGradientBottomCached = CacheColor(lighting, Offsets.LightingGradientBottom,
                out _originalGradientBottom);

            _originalGlobalShadowsCached = false;
            if (Offsets.LightingGlobalShadows > 0)
            {
                var buf = new byte[1];
                if (_reader.ReadBytes(lighting + Offsets.LightingGlobalShadows, buf, 1))
                {
                    _originalGlobalShadows = buf[0];
                    _originalGlobalShadowsCached = true;
                }
            }

            _fullbrightCachedFor = lighting;
            _fullbrightCached = true;
        }

        var white = new Vec3(1f, 1f, 1f);

        if (!enabled)
        {
            bool restored =
                ProcessGameReader.WriteFloat(_reader, lighting + Offsets.LightingBrightness,
                    _originalBrightness) &&
                ProcessGameReader.WriteVec3(_reader, lighting + Offsets.LightingAmbient,
                    _originalAmbient) &&
                ProcessGameReader.WriteVec3(_reader, lighting + Offsets.LightingOutdoorAmbient,
                    _originalOutdoorAmbient) &&
                ProcessGameReader.WriteFloat(_reader, lighting + Offsets.LightingFogEnd,
                    _originalFogEnd);

            if (_originalFogStartCached)
                restored &= ProcessGameReader.WriteFloat(_reader,
                    lighting + Offsets.LightingFogStart, _originalFogStart);
            if (_originalColorShiftTopCached)
                restored &= ProcessGameReader.WriteVec3(_reader,
                    lighting + Offsets.LightingColorShiftTop, _originalColorShiftTop);
            if (_originalColorShiftBottomCached)
                restored &= ProcessGameReader.WriteVec3(_reader,
                    lighting + Offsets.LightingColorShiftBottom, _originalColorShiftBottom);
            if (_originalGradientTopCached)
                restored &= ProcessGameReader.WriteVec3(_reader,
                    lighting + Offsets.LightingGradientTop, _originalGradientTop);
            if (_originalGradientBottomCached)
                restored &= ProcessGameReader.WriteVec3(_reader,
                    lighting + Offsets.LightingGradientBottom, _originalGradientBottom);
            if (_originalGlobalShadowsCached)
                restored &= _reader.WriteBytes(lighting + Offsets.LightingGlobalShadows,
                    [_originalGlobalShadows]);

            _fullbrightCached = false;
            _fullbrightCachedFor = 0;
            return restored;
        }

        // Brightness 10 and white ambient/colour-shift/gradient fields is what
        // the reference writes: ambient alone barely moves a place that has its
        // own sky or ambient tint, and the colour shifts tint every surface.
        // Fog start and end are pushed past any world distance, not just end.
        bool ok =
            ProcessGameReader.WriteFloat(_reader, lighting + Offsets.LightingBrightness, 10f) &&
            ProcessGameReader.WriteVec3(_reader, lighting + Offsets.LightingAmbient, white) &&
            ProcessGameReader.WriteVec3(_reader, lighting + Offsets.LightingOutdoorAmbient, white) &&
            ProcessGameReader.WriteFloat(_reader, lighting + Offsets.LightingFogEnd, 100000f);

        if (Offsets.LightingFogStart > 0)
            ok &= ProcessGameReader.WriteFloat(_reader, lighting + Offsets.LightingFogStart, 100000f);
        if (Offsets.LightingColorShiftTop > 0)
            ok &= ProcessGameReader.WriteVec3(_reader, lighting + Offsets.LightingColorShiftTop, white);
        if (Offsets.LightingColorShiftBottom > 0)
            ok &= ProcessGameReader.WriteVec3(_reader, lighting + Offsets.LightingColorShiftBottom, white);
        if (Offsets.LightingGradientTop > 0)
            ok &= ProcessGameReader.WriteVec3(_reader, lighting + Offsets.LightingGradientTop, white);
        if (Offsets.LightingGradientBottom > 0)
            ok &= ProcessGameReader.WriteVec3(_reader, lighting + Offsets.LightingGradientBottom, white);

        if (ok && _originalGlobalShadowsCached)
            ok &= _reader.WriteBytes(lighting + Offsets.LightingGlobalShadows, [0]);

        return ok;
    }

    private bool CacheColor(long lighting, long offset, out Vec3 value)
    {
        value = Vec3.Zero;
        if (offset <= 0)
            return false;
        var color = ProcessGameReader.ReadVec3(_reader, lighting + offset);
        if (!color.IsFinite)
            return false;
        value = color;
        return true;
    }

    // ---------------------------------------------------- hitbox expander

    /// <summary>Whether the loaded table can write Primitive.Size.</summary>
    public bool CanExpandHitbox => Offsets.PrimitiveSize > 0;

    /// <summary>
    /// Resize every other player's WHOLE RIG — every visible part (Head, torso,
    /// limbs) plus the root — by one factor so that the root's largest
    /// dimension becomes <paramref name="scale"/> studs.
    ///
    /// WHY THE WHOLE RIG AND NOT THE ROOT ALONE. <c>HumanoidRootPart</c> has no
    /// geometry: scaling only it changed the ESP box and the hit volume in
    /// memory, but nothing on the character itself moved on screen, so it read
    /// as "the feature does nothing". The visible parts are what the renderer
    /// draws and what a client-side hit test touches.
    ///
    /// Scaling by a common factor keeps the rig's proportions and its joints
    /// lined up. Originals are saved per primitive the first time it is
    /// touched; switching off restores every size exactly. The local player is
    /// never touched. Returns whether at least one part was written;
    /// <paramref name="partsWritten"/> counts them.
    /// </summary>
    public bool TryExpandHitboxes(float scale, out int partsWritten)
    {
        partsWritten = 0;
        if (!CanExpandHitbox || !float.IsFinite(scale) || !IsGameDataModel)
            return false;

        scale = Math.Clamp(scale, 1f, 500f);

        var players = ReadPlayers();
        var seen = new HashSet<long>();
        var utcNow = DateTime.UtcNow;
        bool wrote = false;

        foreach (var player in players)
        {
            if (player.Address != 0 && player.Address == _localPlayer)
                continue;
            if (LocalHumanoidAddress != 0 && player.HumanoidAddress == LocalHumanoidAddress)
                continue;

            if (!TryOriginalExtent(player, out float extent))
                continue;

            float factor = scale / extent;
            if (!float.IsFinite(factor) || factor <= 0f)
                continue;

            foreach (var part in player.Parts)
            {
                if (part.Primitive == 0 || !RigParts.Contains(part.Name))
                    continue;

                long sizeAddress = part.Primitive + Offsets.PrimitiveSize;
                if (!_originalHitboxes.TryGetValue(part.Primitive, out var saved))
                {
                    var size = ProcessGameReader.ReadVec3(_reader, sizeAddress);
                    if (!SanePartSize(size))
                        continue;

                    saved = new SavedHitbox(size);
                    _originalHitboxes[part.Primitive] = saved;
                }

                saved.LastSeenUtc = utcNow;
                seen.Add(part.Primitive);

                var target = ClampPartSize(Multiply(saved.Original, factor));
                saved.Target = target;
                if (ProcessGameReader.WriteVec3(_reader, sizeAddress, target))
                {
                    wrote = true;
                    partsWritten++;
                }
            }
        }

        // Drop saved state for primitives not seen for a while (their player
        // left the server). Nothing is written to them on the way out: their
        // memory may already belong to something else. The grace period is
        // load-bearing — ONE missed read of a living player must not drop the
        // saved original, or the next read would save the ALREADY ENLARGED
        // size as the original and the character would stay giant after off.
        if (_originalHitboxes.Count > 0)
        {
            foreach (long key in _originalHitboxes.Keys.Where(k => !seen.Contains(k)).ToList())
            {
                if (utcNow - _originalHitboxes[key].LastSeenUtc > TimeSpan.FromSeconds(5))
                    _originalHitboxes.Remove(key);
            }
        }

        return wrote;
    }

    /// <summary>
    /// The largest dimension of the player's root part as it was BEFORE the
    /// expander touched it. Later ticks must use the saved original (the live
    /// value is now the scaled one), or the factor would compound every tick.
    /// </summary>
    private bool TryOriginalExtent(PlayerSnapshot player, out float extent)
    {
        extent = 0f;

        long rootPrimitive = player.Part("HumanoidRootPart")?.Primitive ?? player.RootPrimitive;
        if (rootPrimitive != 0)
        {
            Vec3 size = _originalHitboxes.TryGetValue(rootPrimitive, out var saved)
                ? saved.Original
                : ProcessGameReader.ReadVec3(_reader, rootPrimitive + Offsets.PrimitiveSize);
            if (SanePartSize(size))
                extent = MaxComponent(size);
        }

        if (extent > 0f)
            return true;

        // Root unreadable: fall back to the rig's largest part.
        foreach (var part in player.Parts)
        {
            if (part.Primitive == 0)
                continue;
            Vec3 size = _originalHitboxes.TryGetValue(part.Primitive, out var saved)
                ? saved.Original
                : ProcessGameReader.ReadVec3(_reader, part.Primitive + Offsets.PrimitiveSize);
            if (!SanePartSize(size))
                continue;
            extent = MathF.Max(extent, MaxComponent(size));
        }

        return extent > 0f;
    }

    private static Vec3 Multiply(Vec3 v, float factor) =>
        new(v.X * factor, v.Y * factor, v.Z * factor);

    private static float MaxComponent(Vec3 v) =>
        MathF.Max(MathF.Abs(v.X), MathF.Max(MathF.Abs(v.Y), MathF.Abs(v.Z)));

    /// <summary>Keep a written size inside the range the reader will believe:
    /// a part larger than this is a torn value, not geometry.</summary>
    private static Vec3 ClampPartSize(Vec3 v)
    {
        const float limit = 500f;
        return new Vec3(
            Math.Clamp(v.X, -limit, limit),
            Math.Clamp(v.Y, -limit, limit),
            Math.Clamp(v.Z, -limit, limit));
    }

    /// <summary>
    /// Put every saved part size back. Only a primitive still holding the size
    /// WE wrote is reclaimed; anything else (the game set its own size, or the
    /// address was freed and reused) is left untouched.
    /// </summary>
    public bool RestoreHitboxes()
    {
        bool restored = false;
        if (Offsets.PrimitiveSize > 0)
        {
            foreach (var (primitive, saved) in _originalHitboxes)
            {
                long sizeAddress = primitive + Offsets.PrimitiveSize;
                var current = ProcessGameReader.ReadVec3(_reader, sizeAddress);
                if (!current.IsFinite || current.IsZero)
                    continue;
                if (SameSize(current, saved.Target, 0.02f))
                    restored |= ProcessGameReader.WriteVec3(_reader, sizeAddress, saved.Original);
            }
        }

        _originalHitboxes.Clear();
        return restored;
    }

    private static bool SanePartSize(Vec3 size) =>
        size.IsFinite &&
        MathF.Abs(size.X) <= 512f &&
        MathF.Abs(size.Y) <= 512f &&
        MathF.Abs(size.Z) <= 512f &&
        !size.IsZero;

    private static bool SameSize(Vec3 a, Vec3 b, float tolerance) =>
        Near(a.X, b.X, tolerance) && Near(a.Y, b.Y, tolerance) && Near(a.Z, b.Z, tolerance);

    private static bool Near(float a, float b, float tolerance)
    {
        float scale = MathF.Max(1f, MathF.Max(MathF.Abs(a), MathF.Abs(b)));
        return MathF.Abs(a - b) <= tolerance * scale;
    }

    // ------------------------------------------------------ infinite jump

    /// <summary>The jump-power floor the reference keeps while the feature is
    /// on, so a place that sets JumpPower low still clears height.</summary>
    private const float InfiniteJumpPowerFloor = 50f;

    /// <summary>Whether the loaded table can write Humanoid.Jump or
    /// Humanoid.JumpPower.</summary>
    public bool CanInfiniteJump => Offsets.HumanoidJump > 0 || Offsets.HumanoidJumpPower > 0;

    /// <summary>
    /// Hold the local Humanoid in a jumpable state while enabled: the Jump
    /// byte reads 1 (a jump is requested again every tick) and JumpPower is
    /// raised to at least <see cref="InfiniteJumpPowerFloor"/> when the game
    /// left it lower or non-finite. Both originals are saved per Humanoid and
    /// written back when switched off.
    /// </summary>
    public bool TrySetInfiniteJump(bool enabled)
    {
        if (!CanInfiniteJump)
            return false;
        if (enabled && !IsGameDataModel)
            return false;

        long humanoid = LocalHumanoid();
        if (humanoid == 0)
            return false;

        long jumpOffset = Offsets.HumanoidJump;
        long powerOffset = Offsets.HumanoidJumpPower;

        if (!_infJumpCached || _infJumpCachedFor != humanoid)
        {
            if (jumpOffset > 0)
            {
                var buf = new byte[1];
                if (!_reader.ReadBytes(humanoid + jumpOffset, buf, 1))
                    return false;
                _originalJumpByte = buf[0];
            }

            _infJumpOriginalPowerCached = false;
            _infJumpMirrorOffset = 0;
            if (powerOffset > 0)
            {
                float power = _reader.ReadFloat(humanoid + powerOffset);
                if (float.IsFinite(power))
                {
                    _infJumpOriginalPower = power;
                    _infJumpOriginalPowerCached = true;
                    if (power > 0f)
                        _infJumpMirrorOffset = FindUniqueMirror(humanoid, power, powerOffset);
                }
            }

            _infJumpCached = true;
            _infJumpCachedFor = humanoid;
        }

        bool ok = false;
        long mirrorField = _infJumpMirrorOffset > 0 ? humanoid + _infJumpMirrorOffset : 0;

        if (enabled)
        {
            if (jumpOffset > 0)
                ok |= _reader.WriteBytes(humanoid + jumpOffset, [1]);

            if (powerOffset > 0)
            {
                float current = _reader.ReadFloat(humanoid + powerOffset);
                if (!float.IsFinite(current) || current < InfiniteJumpPowerFloor)
                {
                    ok |= ProcessGameReader.WriteFloat(_reader,
                        humanoid + powerOffset, InfiniteJumpPowerFloor);
                    if (mirrorField != 0)
                        ok |= ProcessGameReader.WriteFloat(_reader,
                            mirrorField, InfiniteJumpPowerFloor);
                }
            }

            return ok;
        }

        // Off: restore both fields when they still hold our values (or the
        // byte is 1), so a game script that changed them in the meantime is
        // not clobbered.
        if (jumpOffset > 0)
        {
            var buf = new byte[1];
            if (_reader.ReadBytes(humanoid + jumpOffset, buf, 1) &&
                (buf[0] == 1 || buf[0] == _originalJumpByte))
            {
                if (buf[0] != _originalJumpByte)
                    ok |= _reader.WriteBytes(humanoid + jumpOffset, [_originalJumpByte]);
                ok = true;
            }
        }

        if (powerOffset > 0 && _infJumpOriginalPowerCached)
        {
            float current = _reader.ReadFloat(humanoid + powerOffset);
            if (float.IsFinite(current) &&
                (MathF.Abs(current - InfiniteJumpPowerFloor) < 0.01f ||
                 MathF.Abs(current - _infJumpOriginalPower) < 0.01f))
            {
                if (MathF.Abs(current - _infJumpOriginalPower) >= 0.01f)
                {
                    ok |= ProcessGameReader.WriteFloat(_reader,
                        humanoid + powerOffset, _infJumpOriginalPower);
                    if (mirrorField != 0)
                        ok |= ProcessGameReader.WriteFloat(_reader,
                            mirrorField, _infJumpOriginalPower);
                }
                ok = true;
            }
        }

        _infJumpCached = false;
        _infJumpCachedFor = 0;
        _infJumpOriginalPowerCached = false;
        _infJumpMirrorOffset = 0;
        return ok;
    }

    /// <summary>Put the camera's own FOV back before the feature is switched off.</summary>
    public bool RestoreFov()
    {
        if (!_fovCached)
            return false;

        long camera = CameraAddress;
        _fovCached = false;
        if (camera == 0 || !float.IsFinite(_originalFov) || _originalFov <= 0f)
            return false;

        return ProcessGameReader.WriteFloat(_reader, camera + Offsets.CameraFieldOfView,
            _originalFov);
    }
}
