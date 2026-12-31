using Zox.Core.Memory;

namespace Zox.Core.Cheats;

public sealed partial class GameSession : IDisposable
{
    // ------------------------------------------------------------ objects

    /// <summary>
    /// Object ESP: name + distance labels for BaseParts in Workspace whose
    /// name matches the filter. Kept deliberately bounded for memory and CPU:
    ///
    ///   * the tree is walked at most once every 1.5 s and at most 700 nodes
    ///     deep, caching up to 400 matching parts;
    ///   * each ESP frame re-reads positions only for those cached parts and
    ///     keeps the 64 nearest labels;
    ///   * an empty filter skips the walk entirely.
    /// </summary>
    private const int MaxObjectNodes = 700;
    private const int MaxObjectCandidates = 400;
    private const int MaxObjectLabels = 64;
    private static readonly TimeSpan ObjectScanInterval = TimeSpan.FromMilliseconds(1500);

    private sealed record ObjectCandidate(long Primitive, string Name);

    private readonly List<ObjectCandidate> _objectCandidates = [];
    private string _objectFilterKey = "";
    private DateTime _nextObjectScan = DateTime.MinValue;
    private long _objectWorkspace;

    private List<EspObject> ReadObjects(
        EspOptions options, Mat4 view, Vec2 viewport, Vec3 cameraPosition)
    {
        string[] tokens = EspObjectFilter.Parse(options.ObjectFilter);
        if (tokens.Length == 0)
            return [];

        string key = string.Join(",", tokens);
        var now = DateTime.UtcNow;
        if (_workspace != _objectWorkspace ||
            !string.Equals(key, _objectFilterKey, StringComparison.Ordinal) ||
            now >= _nextObjectScan)
        {
            _objectWorkspace = _workspace;
            _objectFilterKey = key;
            _nextObjectScan = now + ObjectScanInterval;
            ScanObjects(tokens);
        }

        if (_objectCandidates.Count == 0)
            return [];

        float maxDistance = Math.Clamp(options.ObjectMaxDistance, 50, 5000);
        if (!float.IsFinite(maxDistance))
            maxDistance = 500f;

        var found = new List<EspObject>(16);
        foreach (var candidate in _objectCandidates)
        {
            Vec3 position = ProcessGameReader.ReadVec3(_reader,
                candidate.Primitive + Offsets.PrimitivePosition);
            if (position.IsZero || !position.IsFinite)
                continue;

            float distance = cameraPosition.IsZero
                ? 0f
                : position.DistanceTo(cameraPosition);
            if (distance > maxDistance)
                continue;

            if (!GameMath.WorldToScreen(view, viewport, position, Vec2.Zero, out Vec2 screen))
                continue;

            found.Add(new EspObject
            {
                Name = candidate.Name,
                Distance = distance,
                Screen = screen,
            });
        }

        if (found.Count > MaxObjectLabels)
        {
            found.Sort((a, b) => a.Distance.CompareTo(b.Distance));
            found.RemoveRange(MaxObjectLabels, found.Count - MaxObjectLabels);
        }

        return found;
    }

    private void ScanObjects(IReadOnlyList<string> tokens)
    {
        _objectCandidates.Clear();
        if (_workspace == 0)
            return;

        var queue = new Queue<RbxInstance>();
        queue.Enqueue(new RbxInstance(_workspace, _reader, Offsets));
        int visited = 0;

        while (queue.Count > 0 && visited < MaxObjectNodes && _objectCandidates.Count < MaxObjectCandidates)
        {
            var node = queue.Dequeue();
            visited++;

            foreach (var child in node.GetChildren())
            {
                if (visited + queue.Count < MaxObjectNodes)
                    queue.Enqueue(child);

                long primitive = child.Primitive;
                if (primitive == 0)
                    continue;

                string name = child.Name;
                if (name == "unknown" || RigParts.Contains(name))
                    continue;
                if (!EspObjectFilter.Matches(name, tokens))
                    continue;

                _objectCandidates.Add(new ObjectCandidate(primitive, name));
                if (_objectCandidates.Count >= MaxObjectCandidates)
                    break;
            }
        }
    }
}
