using Zox.Core.Logging;
using Zox.Core.Memory;

namespace Zox.Core.Cheats;

public sealed partial class GameSession : IDisposable
{
    // ------------------------------------------------------------- players

    /// <summary>
    /// Every other player's character, as read this tick.
    ///
    /// Two costs are separated here:
    ///
    ///  * STRUCTURE — the tree walk that finds the humanoid and every part's
    ///    primitive — is cached per Player and redone only when the character
    ///    model pointer changes (respawn). Walking it 250 times a second would
    ///    burn a core for the same answer.
    ///  * POSITIONS change every frame. They are re-read from the cached
    ///    primitives; caching them too was a real bug — boxes and aim froze at
    ///    wherever the player stood when first seen.
    ///
    /// The whole read is throttled to ~66 Hz. That is smooth for boxes and far
    /// more than the camera write needs, and it keeps the read count bounded no
    /// matter how fast the worker ticks.
    /// </summary>
    public List<PlayerSnapshot> ReadPlayers()
    {
        if (_players == 0)
            return [];

        var now = DateTime.UtcNow;
        if (_lastPlayers.Count > 0 && now - _lastPlayerRead < PlayerReadInterval)
            return _lastPlayers;
        _lastPlayerRead = now;

        var result = new List<PlayerSnapshot>();
        int children = 0, playerObjects = 0, withModel = 0;

        foreach (var player in new RbxInstance(_players, _reader, Offsets).GetChildren())
        {
            children++;

            // Players is a container of Players; a class read that failed says
            // "Unknown" and must not throw the player away (the reference does
            // not check the class here at all).
            string className = player.ClassName;
            if (className is not ("Player" or "Unknown"))
                continue;

            playerObjects++;

            long address = player.Address;
            long model = _reader.ReadInt64(address + Offsets.PlayerModelInstance);
            if (model is <= 0 or >= 0x7FFF_FFFF_FFFF)
                model = FindCharacterModel(address);
            if (model == 0)
            {
                // Dead or still loading. The character's primitives are gone,
                // so its cache entry must go too: keeping it was how the ESP
                // painted a corpse at the place it died.
                _characters.Remove(address);
                continue;
            }

            withModel++;

            if (!_characters.TryGetValue(address, out var cached) || cached.ModelAddress != model)
            {
                cached = BuildCharacter(address, model);

                // ONLY a complete character is cached. A model is replicated a
                // frame or two before its Humanoid and parts exist, and caching
                // that empty result (keyed by the model pointer, which then
                // never changes) made the player invisible for the whole life
                // of that character.
                if (cached.Snapshot is not null)
                    _characters[address] = cached;
            }
            else if (cached.Snapshot is { } previous)
            {
                // Positions are re-read from cached primitives. When a respawn
                // swaps the Humanoid or frees the parts without changing the
                // model pointer, those reads return the last living values —
                // the box that never updates. A null here means "the cache is
                // no longer describing a character", so rebuild it.
                var refreshed = RefreshPositions(previous);
                if (refreshed is null)
                {
                    cached = BuildCharacter(address, model);
                    if (cached.Snapshot is not null)
                        _characters[address] = cached;
                }
                else
                {
                    cached.Snapshot = refreshed;
                }
            }

            // A dead character stays readable for a few frames and its model is
            // still parented while it ragdolls. Health is the liveness signal:
            // without it the ESP and the aim both kept the corpse.
            if (cached.Snapshot is { } snapshot && snapshot.Health > 0f)
                result.Add(snapshot);
        }

        // Prune characters of players who left; without this the dictionary
        // grows for the life of the session.
        if (_characters.Count > result.Count + 8)
        {
            var live = result.Select(p => p.Address).ToHashSet();
            foreach (long key in _characters.Keys.Where(k => !live.Contains(k)).ToList())
                _characters.Remove(key);
        }

        ResolveLocalPlayer(result);

        _lastPlayers = result;
        LastPlayerCount = result.Count;
        LastPlayersNote = $"{children} children, {playerObjects} Player(s), " +
                          $"{withModel} with a model, {result.Count} read";
        return result;
    }

    /// <summary>
    /// Which of the read characters is the local player, and where its head is.
    ///
    /// <c>Player.LocalPlayer</c> is the fast answer and the one already known
    /// from Refresh, but it is read once per root refresh and it named the
    /// desktop app's player while only that DataModel was resolved — after the
    /// join swapped the DataModel it stayed a pointer into the app's Players,
    /// matched nothing, and "self head none" was the result. The ESP then drew
    /// a box around you and the aimbot was allowed to pick you.
    ///
    /// The camera names its subject, and that subject belongs to the local
    /// character: finding the read Humanoid equal to it identifies you without
    /// depending on a stale pointer. Either way the answer is cached back into
    /// <see cref="_localPlayer"/>, so the aimbot's self-skip is correct too.
    /// </summary>
    private void ResolveLocalPlayer(List<PlayerSnapshot> players)
    {
        PlayerSnapshot? local = null;

        if (_localPlayer != 0)
        {
            foreach (var player in players)
            {
                if (player.Address != _localPlayer)
                    continue;
                local = player;
                break;
            }
        }

        if (local is null)
        {
            long subject = CameraSubjectAddress;
            if (subject != 0)
            {
                foreach (var player in players)
                {
                    if (player.HumanoidAddress != subject &&
                        player.RootPrimitive != subject &&
                        !player.Parts.Any(part => part.Primitive == subject))
                        continue;

                    local = player;
                    _localPlayer = player.Address;
                    break;
                }
            }
        }

        HasLocalPlayer = local is not null;
        LocalHumanoidAddress = local?.HumanoidAddress ?? 0;
        LocalHeadPosition = local is null
            ? Vec3.Zero
            : local.Part("Head")?.Position ?? (local.Root.IsZero ? Vec3.Zero : local.Root);
    }

    /// <summary>Whether the last read pass found the local player's character.
    /// The ESP skips you, so without this "alone in the server" and "you were
    /// never found, so you are drawn like an enemy" look the same.</summary>
    public bool HasLocalPlayer { get; private set; }

    /// <summary>The local character's Humanoid, or 0. The ESP already resolves
    /// the local head; the movement writes need the Humanoid, which is the same
    /// object's owner.</summary>
    public long LocalHumanoidAddress { get; private set; }

    /// <summary>What the camera is looking at: a Humanoid for a character,
    /// or a part. This is the local player identification that does not depend
    /// on a pointer read at join time.</summary>
    private long CameraSubjectAddress
    {
        get
        {
            long camera = CameraAddress;
            if (camera == 0 || Offsets.CameraCameraSubject <= 0)
                return 0;

            long subject = _reader.ReadInt64(camera + Offsets.CameraCameraSubject);
            return subject is > 0 and < 0x7FFF_FFFF_FFFF ? subject : 0;
        }
    }

    /// <summary>
    /// The character Model child of a Player, for builds where
    /// <c>Player.ModelInstance</c> does not point at it any more.
    ///
    /// A player's children include PlayerScripts/PlayerGui/Backpack and the
    /// character; the character is the only Model that owns a Humanoid. This is
    /// the reference's own object-graph question asked one level differently, and
    /// it costs a handful of reads only while the offset yields nothing.
    /// </summary>
    private long FindCharacterModel(long playerAddress)
    {
        foreach (var child in new RbxInstance(playerAddress, _reader, Offsets).GetChildren())
        {
            if (!string.Equals(child.ClassName, "Model", StringComparison.Ordinal))
                continue;

            if (child.FindFirstChildByClass("Humanoid") is not null)
                return child.Address;
        }

        return 0;
    }

    /// <summary>Re-read the moving values of a cached character. The part
    /// primitives, the humanoid and the rig shape are reused.</summary>
    private PlayerSnapshot? RefreshPositions(PlayerSnapshot previous)
    {
        float health = _reader.ReadFloat(previous.HumanoidAddress + Offsets.HumanoidHealth);
        float maxHealth = _reader.ReadFloat(previous.HumanoidAddress + Offsets.HumanoidMaxHealth);

        // The Humanoid is the anchor of the cache. When it is gone the number
        // is not a health any more, and nothing read from the cached parts can
        // be trusted — the caller rebuilds instead of reusing this.
        if (!float.IsFinite(health) || !float.IsFinite(maxHealth) || maxHealth <= 0f)
            return null;

        var parts = new List<PartInfo>(previous.Parts.Count);
        Vec3 root = Vec3.Zero;
        long rootPrimitive = previous.RootPrimitive;

        foreach (var part in previous.Parts)
        {
            var position = ProcessGameReader.ReadVec3(_reader,
                part.Primitive + Offsets.PrimitivePosition);
            var velocity = ProcessGameReader.ReadVec3(_reader,
                part.Primitive + Offsets.PrimitiveVelocity);

            parts.Add(part with { Position = position, Velocity = velocity });

            if (string.Equals(part.Name, "HumanoidRootPart", StringComparison.Ordinal))
            {
                root = position;
                rootPrimitive = part.Primitive;
            }
        }

        if (root.IsZero)
        {
            var head = parts.FirstOrDefault(p => p.Name == "Head" && !p.Position.IsZero)
                       ?? parts.FirstOrDefault(p => !p.Position.IsZero);
            if (head is not null)
            {
                root = head.Position;
                rootPrimitive = head.Primitive;
            }
        }

        // Every part read zero. That is not a character standing at the origin,
        // it is freed primitives behind a still-valid model pointer.
        if (root.IsZero)
            return null;

        return new PlayerSnapshot
        {
            Address = previous.Address,
            Name = previous.Name,
            ModelAddress = previous.ModelAddress,
            HumanoidAddress = previous.HumanoidAddress,
            RootPrimitive = rootPrimitive,
            Root = root,
            Health = health,
            MaxHealth = maxHealth <= 0 ? previous.MaxHealth : maxHealth,
            IsR15 = previous.IsR15,
            Parts = parts,
        };
    }

    private sealed class CachedCharacter
    {
        public long ModelAddress { get; init; }
        public PlayerSnapshot? Snapshot { get; set; }
    }

    private CachedCharacter BuildCharacter(long playerAddress, long model)
    {
        var cache = new CachedCharacter { ModelAddress = model };

        var modelInstance = new RbxInstance(model, _reader, Offsets);
        var humanoid = modelInstance.FindFirstChildByClass("Humanoid")
                       ?? modelInstance.FindFirstChild("Humanoid");
        if (humanoid is null)
            return cache;                             // still loading

        long humanoidAddress = humanoid.Value.Address;
        float health = _reader.ReadFloat(humanoidAddress + Offsets.HumanoidHealth);
        float maxHealth = _reader.ReadFloat(humanoidAddress + Offsets.HumanoidMaxHealth);

        long rootPrimitive = 0;
        Vec3 root = Vec3.Zero;

        long hrpAddress = _reader.ReadInt64(humanoidAddress + Offsets.HumanoidRootPart);
        if (hrpAddress is > 0 and < 0x7FFF_FFFF_FFFF)
        {
            var hrp = new RbxInstance(hrpAddress, _reader, Offsets);
            rootPrimitive = hrp.Primitive;
            root = hrp.Position;
        }

        // Breadth-first over the character, capped: a rig is well under 100
        // nodes, and an uncapped walk on a corrupt pointer would not terminate.
        // ONLY the named parts of a rig are geometry. A character subtree also
        // holds non-BaseParts (scripts value objects, attachments, animation
        // controllers), and reading `Primitive` out of those lands on an
        // unrelated field that can look like a heap pointer — which produced
        // bogus parts at garbage positions, poisoned the ESP box bounds and
        // distorted "nearest part" aiming. The reference enumerates the rig's
        // named parts for exactly this reason.
        var parts = new List<PartInfo>(32);
        var queue = new Queue<RbxInstance>();
        var found = new HashSet<string>(StringComparer.Ordinal);
        queue.Enqueue(modelInstance);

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
                if (!RigParts.Contains(name) || !found.Add(name))
                    continue;

                parts.Add(new PartInfo(
                    name,
                    child.Address,
                    primitive,
                    ProcessGameReader.ReadVec3(_reader, primitive + Offsets.PrimitivePosition),
                    ProcessGameReader.ReadVec3(_reader, primitive + Offsets.PrimitiveSize),
                    ProcessGameReader.ReadVec3(_reader, primitive + Offsets.PrimitiveVelocity)));
            }
        }

        if (root.IsZero)
        {
            var head = parts.FirstOrDefault(p => p.Name == "Head" && !p.Position.IsZero)
                       ?? parts.FirstOrDefault(p => !p.Position.IsZero);
            if (head is not null)
            {
                root = head.Position;
                rootPrimitive = head.Primitive;
            }
        }

        string playerName = new RbxInstance(playerAddress, _reader, Offsets).Name;

        cache.Snapshot = new PlayerSnapshot
        {
            Address = playerAddress,
            Name = playerName,
            ModelAddress = model,
            HumanoidAddress = humanoidAddress,
            RootPrimitive = rootPrimitive,
            Root = root,
            Health = health,
            MaxHealth = maxHealth <= 0 ? 100f : maxHealth,
            IsR15 = parts.Any(p => p.Name == "UpperTorso"),
            Parts = parts,
        };

        return cache;
    }
}
