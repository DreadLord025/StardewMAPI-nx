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
                Volatile.Write(ref _pendingCount, PendingDisposals.Count);
            }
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
                    {
                        Volatile.Write(ref _pendingCount, 0);
                        break;
                    }

                    batch = PendingDisposals.ToArray();
                    PendingDisposals.Clear();
                    Volatile.Write(ref _pendingCount, 0);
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
        private readonly object _contentLock = new();
        private readonly List<IDisposable> _disposableAssets = new();
        private bool _disposed;
        private HashSet<string>? _evictionSweepSeen;
        private HashSet<string>? _evictionReferenced;

        public ContentManager(IServiceProvider services)
        {
            _ = services;
        }

        protected Dictionary<string, object> LoadedAssets { get; } = new(StringComparer.OrdinalIgnoreCase);

        public int LoadedAssetCount
        {
            get { lock (_contentLock) return LoadedAssets.Count; }
        }

        public void Dispose()
        {
            lock (_contentLock)
            {
                if (_disposed)
                    return;
                Unload();
                _disposed = true;
            }
        }

        public virtual void Unload()
        {
            List<IDisposable> toDispose;
            lock (_contentLock)
            {
                toDispose = new List<IDisposable>(_disposableAssets);
                _disposableAssets.Clear();
                LoadedAssets.Clear();
            }

            foreach (IDisposable disposable in toDispose)
                disposable.Dispose();
        }

        internal void RecordDisposable(IDisposable disposable)
        {
            if (disposable == null)
                return;
            lock (_contentLock)
            {
                if (!_disposableAssets.Contains(disposable))
                    _disposableAssets.Add(disposable);
            }
        }

        private static bool IsProtectedName(ICollection<string>? protectedNames, string key)
        {
            if (protectedNames == null || protectedNames.Count == 0)
                return false;
            if (protectedNames.Contains(key))
                return true;
            foreach (string name in protectedNames)
            {
                if (string.IsNullOrEmpty(name))
                    continue;
                if (key.Length > name.Length &&
                    (key.StartsWith(name + ".", StringComparison.OrdinalIgnoreCase) ||
                     key.StartsWith(name + "_international", StringComparison.OrdinalIgnoreCase)))
                {
                    return true;
                }
            }
            return false;
        }

        public List<string> SelectIdleAssets(Type? assetType, ICollection<string>? protectedNames, IList<string>? extraCandidates, int maxCandidates, out int scanned)
        {
            scanned = 0;
            var candidates = new List<string>();
            lock (_contentLock)
            {
                if (_disposed || assetType == null || maxCandidates <= 0)
                    return candidates;

                HashSet<string>? seen = _evictionSweepSeen;
                var candidateSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                if (extraCandidates != null)
                {
                    for (int i = 0; i < extraCandidates.Count && candidates.Count < maxCandidates; i++)
                    {
                        string assetName = extraCandidates[i];
                        if (string.IsNullOrEmpty(assetName))
                            continue;
                        string key = assetName.Replace('\\', '/');
                        if (IsProtectedName(protectedNames, key))
                            continue;
                        if (candidateSet.Add(key) && LoadedAssets.ContainsKey(key))
                            candidates.Add(key);
                        // Localized cache keys (AssetName.<locale> / _international) are not in the
                        // protected/released lists under the authored name: match them by prefix.
                        foreach (string loadedKey in LoadedAssets.Keys)
                        {
                            if (candidates.Count >= maxCandidates)
                                break;
                            if (loadedKey.Length <= key.Length)
                                continue;
                            if (!(loadedKey.StartsWith(key + ".", StringComparison.OrdinalIgnoreCase) ||
                                  loadedKey.StartsWith(key + "_international", StringComparison.OrdinalIgnoreCase)))
                                continue;
                            if (IsProtectedName(protectedNames, loadedKey) || !assetType.IsInstanceOfType(LoadedAssets[loadedKey]))
                                continue;
                            if (candidateSet.Add(loadedKey))
                                candidates.Add(loadedKey);
                        }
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
                    if (candidates.Count >= maxCandidates)
                        continue;
                    if (entry.Value == null || !assetType.IsInstanceOfType(entry.Value))
                        continue;
                    if (IsProtectedName(protectedNames, entry.Key))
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
                if (idleAdded == 0 && skippedReferenced && candidates.Count == 0)
                    _evictionReferenced = null;
                return candidates;
            }
        }

        public int EvictUnreferencedAssets(IList<string>? assetKeys, Type? assetType)
        {
            lock (_contentLock)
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
            HashSet<string> referenced = _evictionReferenced != null
                ? new HashSet<string>(_evictionReferenced, StringComparer.OrdinalIgnoreCase)
                : new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                for (int i = 0; i < weak.Count; i++)
                {
                    object? target = weak[i].Target;
                    if (target != null)
                    {
                        LoadedAssets[keys[i]] = target;
                        if (target is IDisposable disposable && !_disposableAssets.Contains(disposable))
                            _disposableAssets.Add(disposable);
                        referenced.Add(keys[i]);
                    }
                    else
                    {
                        evicted++;
                    }
                }
                _evictionReferenced = referenced.Count > 0 ? referenced : null;
            }
            catch
            {
                // Never leave removed entries/ownership lost if the restore step fails.
                for (int i = 0; i < weak.Count; i++)
                {
                    object? target = weak[i].Target;
                    if (target == null)
                        continue;
                    LoadedAssets[keys[i]] = target;
                    if (target is IDisposable disposable && !_disposableAssets.Contains(disposable))
                        _disposableAssets.Add(disposable);
                }
                throw;
            }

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
