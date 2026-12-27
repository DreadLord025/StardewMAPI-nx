using System.Runtime.CompilerServices;

namespace Microsoft.Xna.Framework.Content
{
    /// <summary>
    /// Reference-only functional copy of the compat <c>ContentEviction</c> main-thread disposal queue:
    /// finalized resources are queued thread-safely and disposed by <see cref="Pump"/> on the calling thread.
    /// </summary>
    public static class ContentEviction
    {
        private static readonly object PendingLock = new();
        private static readonly List<IDisposable> PendingDisposals = new();
        private static int _pendingCount;

        public static bool HasPendingDisposals => Volatile.Read(ref _pendingCount) > 0;

        public static void EnqueueFinalized(IDisposable resource)
        {
            if (resource == null)
                return;

            lock (PendingLock)
            {
                PendingDisposals.Add(resource);
            }
            Interlocked.Increment(ref _pendingCount);
        }

        public static int Pump()
        {
            if (Volatile.Read(ref _pendingCount) == 0)
                return 0;

            int disposed = 0;
            while (true)
            {
                IDisposable[] batch;
                lock (PendingLock)
                {
                    if (PendingDisposals.Count == 0)
                        break;
                    batch = PendingDisposals.ToArray();
                    PendingDisposals.Clear();
                }

                foreach (IDisposable resource in batch)
                {
                    try
                    {
                        resource.Dispose();
                    }
                    catch
                    {
                        // A finalized resource that fails to dispose must not break the pump for the others.
                    }
                    disposed++;
                }
            }

            Interlocked.Exchange(ref _pendingCount, 0);
            return disposed;
        }
    }

    /// <summary>
    /// Reference-only functional subset of MonoGame <c>ContentManager</c> for the compat
    /// content-cache eviction API (<see cref="SelectIdleAssets"/> / <see cref="EvictUnreferencedAssets"/>)
    /// used by ContentCacheTuning and ModContent.Tests when the compat DLL is absent (for example CI).
    /// </summary>
    public class ContentManager
    {
        private readonly List<IDisposable> _disposableAssets = new();
        private bool _disposed;
        private HashSet<string>? _evictionSweepSeen;
        private HashSet<string>? _evictionReferenced;

        public ContentManager(IServiceProvider services)
        {
            _ = services;
        }

        protected Dictionary<string, object> LoadedAssets { get; } = new(StringComparer.OrdinalIgnoreCase);

        public int LoadedAssetCount => LoadedAssets.Count;

        public void Dispose()
        {
            _disposed = true;
        }

        public List<string> SelectIdleAssets(Type? assetType, ICollection<string>? protectedNames, IList<string>? extraCandidates, int maxCandidates, out int scanned)
        {
            scanned = 0;
            var candidates = new List<string>();
            if (_disposed || assetType == null)
                return candidates;

            HashSet<string>? seen = _evictionSweepSeen;
            var candidateSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            if (extraCandidates != null)
            {
                for (int i = 0; i < extraCandidates.Count; i++)
                {
                    string assetName = extraCandidates[i];
                    if (string.IsNullOrEmpty(assetName))
                        continue;
                    string key = assetName.Replace('\\', '/');
                    if (protectedNames != null && protectedNames.Contains(key))
                        continue;
                    if (candidateSet.Add(key))
                        candidates.Add(key);
                }
            }

            HashSet<string>? referenced = _evictionReferenced;
            var currentKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int idleAdded = 0;
            bool skippedReferenced = false;
            foreach (KeyValuePair<string, object> entry in LoadedAssets)
            {
                currentKeys.Add(entry.Key);
                scanned++;
                if (idleAdded >= maxCandidates)
                    continue;
                if (entry.Value == null || !assetType.IsInstanceOfType(entry.Value))
                    continue;
                if (protectedNames != null && protectedNames.Contains(entry.Key))
                    continue;
                if (seen == null || !seen.Contains(entry.Key))
                    continue;
                if (referenced != null && referenced.Contains(entry.Key))
                {
                    skippedReferenced = true;
                    continue;
                }
                if (candidateSet.Add(entry.Key))
                {
                    candidates.Add(entry.Key);
                    idleAdded++;
                }
            }

            _evictionSweepSeen = currentKeys;
            if (idleAdded == 0 && skippedReferenced)
                _evictionReferenced = null;
            return candidates;
        }

        public int EvictUnreferencedAssets(IList<string>? assetKeys, Type? assetType)
        {
            if (_disposed || assetKeys == null || assetKeys.Count == 0 || assetType == null)
                return 0;

            var keys = new List<string>(assetKeys.Count);
            var weak = new List<WeakReference>(assetKeys.Count);
            PrepareEviction(assetKeys, assetType, keys, weak);
            if (keys.Count == 0)
                return 0;
            return FinishEviction(weak, keys);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private void PrepareEviction(IList<string> assetKeys, Type assetType, List<string> keys, List<WeakReference> weak)
        {
            for (int i = 0; i < assetKeys.Count; i++)
            {
                string assetName = assetKeys[i];
                if (string.IsNullOrEmpty(assetName))
                    continue;

                string key = assetName.Replace('\\', '/');
                if (!LoadedAssets.TryGetValue(key, out object? asset) || asset == null || !assetType.IsInstanceOfType(asset))
                    continue;

                LoadedAssets.Remove(key);
                if (asset is IDisposable disposable)
                    _disposableAssets.Remove(disposable);
                keys.Add(key);
                weak.Add(new WeakReference(asset));
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private int FinishEviction(List<WeakReference> weak, List<string> keys)
        {
            CollectForEviction();

            int evicted = 0;
            HashSet<string>? referenced = null;
            for (int i = 0; i < weak.Count; i++)
            {
                object? target = weak[i].Target;
                if (target != null)
                {
                    LoadedAssets[keys[i]] = target;
                    referenced ??= new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    referenced.Add(keys[i]);
                }
                else
                {
                    evicted++;
                }
            }
            _evictionReferenced = referenced;

            if (evicted > 0)
            {
                GC.WaitForPendingFinalizers();
                ContentEviction.Pump();
            }
            return evicted;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void CollectForEviction()
        {
            GC.Collect();
        }
    }
}
