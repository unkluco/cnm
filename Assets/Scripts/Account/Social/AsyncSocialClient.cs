using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using UnityEngine;

namespace LightSouls.Account.Social
{
    [Serializable]
    internal sealed class CachedSeedGhosts
    {
        public int seed;
        public List<DailyGhostEntryDto> ghosts = new List<DailyGhostEntryDto>();
    }

    [Serializable]
    internal sealed class CachedDungeonGravestones
    {
        public string dungeonId = string.Empty;
        public List<GravestoneEntryDto> gravestones = new List<GravestoneEntryDto>();
    }

    [Serializable]
    internal sealed class AsyncSocialCacheFile
    {
        public int schemaVersion = 1;
        public List<CachedSeedGhosts> seeds = new List<CachedSeedGhosts>();
        public List<CachedDungeonGravestones> dungeons = new List<CachedDungeonGravestones>();
    }

    public sealed class AsyncSocialUploadResult
    {
        public bool AcceptedLocal;
        public bool SyncedOnline;
        public bool KeptInTop;
        public int Rank;
        public string ErrorCode = string.Empty;
        public string ErrorMessage = string.Empty;
    }

    public sealed class AsyncSocialGhostFetchResult
    {
        public bool FromCache;
        public bool SyncedOnline;
        public string ErrorCode = string.Empty;
        public List<DailyGhostEntryDto> Ghosts = new List<DailyGhostEntryDto>();
    }

    public sealed class AsyncSocialGravestoneFetchResult
    {
        public bool FromCache;
        public bool SyncedOnline;
        public string ErrorCode = string.Empty;
        public List<GravestoneEntryDto> Gravestones = new List<GravestoneEntryDto>();
    }

    /// <summary>
    /// Offline-safe client for asynchronous Daily Ghosts and Fallen Gravestones.
    /// Persists a bounded atomic JSON cache so gameplay never stalls when offline.
    /// </summary>
    public sealed class AsyncSocialClient
    {
        public const int MaxGhostWireBytes = 16384;
        public const int MaxGhostsPerSeed = 5;
        public const int MaxCachedSeeds = 5;
        public const int MaxGravestonesPerDungeon = 12;
        public const int MaxCachedDungeons = 8;
        public const int MaxCacheBytes = 131072;
        private const string DefaultCacheFileName = "async_social_cache.json";

        private readonly IProfileApi _api;
        private readonly string _cachePath;
        private AsyncSocialCacheFile _cache;

        public string CachePath => _cachePath;

        public AsyncSocialClient(IProfileApi api, string cachePath = null)
        {
            _api = api;
            _cachePath = string.IsNullOrWhiteSpace(cachePath)
                ? Path.Combine(Application.persistentDataPath, DefaultCacheFileName)
                : cachePath;
            _cache = LoadCache();
        }

        public async Task<AsyncSocialUploadResult> UploadDailyGhostAsync(int seed, int score, int durationMs, string payloadBase64)
        {
            var result = new AsyncSocialUploadResult();
            if (seed <= 0 || durationMs <= 0 || score < 0 || string.IsNullOrWhiteSpace(payloadBase64))
            {
                result.ErrorCode = "INVALID_GHOST_INPUT";
                result.ErrorMessage = "Invalid ghost parameters.";
                return result;
            }

            var req = new DailyGhostUploadRequestDto
            {
                score = score,
                durationMs = durationMs,
                payloadBase64 = payloadBase64.Trim()
            };

            if (Encoding.UTF8.GetByteCount(JsonUtility.ToJson(req)) > MaxGhostWireBytes)
            {
                result.ErrorCode = "GHOST_PAYLOAD_TOO_LARGE";
                result.ErrorMessage = "Ghost payload exceeds 16 KB limit.";
                return result;
            }

            // Always cache locally first so offline Daily Runs keep personal best ghosts.
            UpsertCachedGhost(seed, new DailyGhostEntryDto
            {
                seed = seed,
                displayName = string.IsNullOrEmpty(AccountSession.DisplayName) ? "Local" : AccountSession.DisplayName,
                score = score,
                durationMs = durationMs,
                payloadBase64 = req.payloadBase64,
                payloadBytes = req.payloadBase64.Length,
                createdAt = DateTime.UtcNow.ToString("O")
            });
            SaveCache();
            result.AcceptedLocal = true;

            if (_api == null || !AccountSession.IsCloudSyncEnabled)
            {
                result.ErrorCode = _api == null ? "API_MISSING" : "OFFLINE_OR_LOGGED_OUT";
                return result;
            }

            ApiResult<DailyGhostUploadResponseDto> apiResult = await _api.UploadDailyGhostAsync(AccountSession.AccessToken, seed, req);
            if (apiResult != null && apiResult.Success && apiResult.Data != null && apiResult.Data.accepted)
            {
                result.SyncedOnline = true;
                result.KeptInTop = apiResult.Data.keptInTop;
                result.Rank = apiResult.Data.rank;
                return result;
            }

            result.ErrorCode = apiResult != null && !string.IsNullOrEmpty(apiResult.ErrorCode) ? apiResult.ErrorCode : "NETWORK_UNAVAILABLE";
            result.ErrorMessage = apiResult != null ? apiResult.ErrorMessage : "Cloud upload failed.";
            return result;
        }

        public async Task<AsyncSocialGhostFetchResult> GetDailyGhostsAsync(int seed, int limit = MaxGhostsPerSeed)
        {
            int clampedLimit = Mathf.Clamp(limit, 1, MaxGhostsPerSeed);
            var result = new AsyncSocialGhostFetchResult();

            if (_api != null)
            {
                ApiResult<DailyGhostListResponseDto> apiResult = await _api.GetDailyGhostsAsync(seed, clampedLimit);
                if (apiResult != null && apiResult.Success && apiResult.Data != null && apiResult.Data.ghosts != null)
                {
                    ReplaceCachedGhosts(seed, apiResult.Data.ghosts);
                    SaveCache();
                    result.SyncedOnline = true;
                    result.FromCache = false;
                    CopyUpTo(apiResult.Data.ghosts, result.Ghosts, clampedLimit);
                    return result;
                }
                result.ErrorCode = apiResult != null && !string.IsNullOrEmpty(apiResult.ErrorCode) ? apiResult.ErrorCode : "NETWORK_UNAVAILABLE";
            }
            else
            {
                result.ErrorCode = "API_MISSING";
            }

            result.FromCache = true;
            CachedSeedGhosts cached = FindSeedBucket(seed);
            if (cached != null && cached.ghosts != null)
            {
                CopyUpTo(cached.ghosts, result.Ghosts, clampedLimit);
            }
            return result;
        }

        public async Task<AsyncSocialUploadResult> UploadGravestoneAsync(string dungeonId, GravestoneUploadRequestDto request)
        {
            var result = new AsyncSocialUploadResult();
            if (string.IsNullOrWhiteSpace(dungeonId) || request == null)
            {
                result.ErrorCode = "INVALID_GRAVESTONE_INPUT";
                result.ErrorMessage = "dungeonId and request are required.";
                return result;
            }

            string cleanDungeon = dungeonId.Trim();
            var sanitized = new GravestoneUploadRequestDto
            {
                epitaphCode = string.IsNullOrEmpty(request.epitaphCode) ? "ink_spent" : request.epitaphCode.Trim(),
                causeCode = string.IsNullOrEmpty(request.causeCode) ? "enemy_swarm" : request.causeCode.Trim(),
                floorDepth = Mathf.Clamp(request.floorDepth, 1, 999),
                roomIndex = Mathf.Clamp(request.roomIndex, 0, 256),
                posX = Mathf.Clamp(request.posX, -500f, 500f),
                posZ = Mathf.Clamp(request.posZ, -500f, 500f),
                dominantGlyph = string.IsNullOrEmpty(request.dominantGlyph) ? "slash" : request.dominantGlyph.Trim().ToLowerInvariant()
            };

            AddCachedGravestone(cleanDungeon, new GravestoneEntryDto
            {
                gravestoneId = Guid.NewGuid().ToString("N"),
                dungeonId = cleanDungeon,
                epitaphCode = sanitized.epitaphCode,
                causeCode = sanitized.causeCode,
                floorDepth = sanitized.floorDepth,
                roomIndex = sanitized.roomIndex,
                posX = sanitized.posX,
                posZ = sanitized.posZ,
                dominantGlyph = sanitized.dominantGlyph,
                createdAt = DateTime.UtcNow.ToString("O")
            });
            SaveCache();
            result.AcceptedLocal = true;

            if (_api == null || !AccountSession.IsCloudSyncEnabled)
            {
                result.ErrorCode = _api == null ? "API_MISSING" : "OFFLINE_OR_LOGGED_OUT";
                return result;
            }

            ApiResult<GravestoneUploadResponseDto> apiResult = await _api.UploadGravestoneAsync(AccountSession.AccessToken, cleanDungeon, sanitized);
            if (apiResult != null && apiResult.Success && apiResult.Data != null && apiResult.Data.accepted)
            {
                result.SyncedOnline = true;
                return result;
            }

            result.ErrorCode = apiResult != null && !string.IsNullOrEmpty(apiResult.ErrorCode) ? apiResult.ErrorCode : "NETWORK_UNAVAILABLE";
            result.ErrorMessage = apiResult != null ? apiResult.ErrorMessage : "Cloud upload failed.";
            return result;
        }

        public async Task<AsyncSocialGravestoneFetchResult> GetDungeonGravestonesAsync(string dungeonId, int limit = 3)
        {
            int clampedLimit = Mathf.Clamp(limit, 1, 3);
            var result = new AsyncSocialGravestoneFetchResult();
            if (string.IsNullOrWhiteSpace(dungeonId))
            {
                result.ErrorCode = "INVALID_DUNGEON_ID";
                return result;
            }

            string cleanDungeon = dungeonId.Trim();
            if (_api != null)
            {
                ApiResult<GravestoneListResponseDto> apiResult = await _api.GetDungeonGravestonesAsync(cleanDungeon, clampedLimit);
                if (apiResult != null && apiResult.Success && apiResult.Data != null && apiResult.Data.gravestones != null)
                {
                    ReplaceCachedGravestones(cleanDungeon, apiResult.Data.gravestones);
                    SaveCache();
                    result.SyncedOnline = true;
                    result.FromCache = false;
                    CopyUpTo(apiResult.Data.gravestones, result.Gravestones, clampedLimit);
                    return result;
                }
                result.ErrorCode = apiResult != null && !string.IsNullOrEmpty(apiResult.ErrorCode) ? apiResult.ErrorCode : "NETWORK_UNAVAILABLE";
            }
            else
            {
                result.ErrorCode = "API_MISSING";
            }

            result.FromCache = true;
            CachedDungeonGravestones cached = FindDungeonBucket(cleanDungeon);
            if (cached != null && cached.gravestones != null)
            {
                CopyUpTo(cached.gravestones, result.Gravestones, clampedLimit);
            }
            return result;
        }

        private CachedSeedGhosts FindSeedBucket(int seed)
        {
            for (int i = 0; i < _cache.seeds.Count; i++)
            {
                if (_cache.seeds[i].seed == seed)
                {
                    return _cache.seeds[i];
                }
            }
            return null;
        }

        private CachedDungeonGravestones FindDungeonBucket(string dungeonId)
        {
            for (int i = 0; i < _cache.dungeons.Count; i++)
            {
                if (string.Equals(_cache.dungeons[i].dungeonId, dungeonId, StringComparison.OrdinalIgnoreCase))
                {
                    return _cache.dungeons[i];
                }
            }
            return null;
        }

        private void UpsertCachedGhost(int seed, DailyGhostEntryDto entry)
        {
            CachedSeedGhosts bucket = FindSeedBucket(seed);
            if (bucket == null)
            {
                bucket = new CachedSeedGhosts { seed = seed };
                _cache.seeds.Insert(0, bucket);
                if (_cache.seeds.Count > MaxCachedSeeds)
                {
                    _cache.seeds.RemoveRange(MaxCachedSeeds, _cache.seeds.Count - MaxCachedSeeds);
                }
            }

            bucket.ghosts.Add(entry);
            bucket.ghosts.Sort((a, b) =>
            {
                int scoreCmp = b.score.CompareTo(a.score);
                return scoreCmp != 0 ? scoreCmp : a.durationMs.CompareTo(b.durationMs);
            });
            if (bucket.ghosts.Count > MaxGhostsPerSeed)
            {
                bucket.ghosts.RemoveRange(MaxGhostsPerSeed, bucket.ghosts.Count - MaxGhostsPerSeed);
            }
            for (int i = 0; i < bucket.ghosts.Count; i++)
            {
                bucket.ghosts[i].rank = i + 1;
            }
        }

        private void ReplaceCachedGhosts(int seed, List<DailyGhostEntryDto> ghosts)
        {
            CachedSeedGhosts bucket = FindSeedBucket(seed);
            if (bucket == null)
            {
                bucket = new CachedSeedGhosts { seed = seed };
                _cache.seeds.Insert(0, bucket);
                if (_cache.seeds.Count > MaxCachedSeeds)
                {
                    _cache.seeds.RemoveRange(MaxCachedSeeds, _cache.seeds.Count - MaxCachedSeeds);
                }
            }

            bucket.ghosts.Clear();
            CopyUpTo(ghosts, bucket.ghosts, MaxGhostsPerSeed);
        }

        private void AddCachedGravestone(string dungeonId, GravestoneEntryDto entry)
        {
            CachedDungeonGravestones bucket = FindDungeonBucket(dungeonId);
            if (bucket == null)
            {
                bucket = new CachedDungeonGravestones { dungeonId = dungeonId };
                _cache.dungeons.Insert(0, bucket);
                if (_cache.dungeons.Count > MaxCachedDungeons)
                {
                    _cache.dungeons.RemoveRange(MaxCachedDungeons, _cache.dungeons.Count - MaxCachedDungeons);
                }
            }

            bucket.gravestones.Insert(0, entry);
            if (bucket.gravestones.Count > MaxGravestonesPerDungeon)
            {
                bucket.gravestones.RemoveRange(MaxGravestonesPerDungeon, bucket.gravestones.Count - MaxGravestonesPerDungeon);
            }
        }

        private void ReplaceCachedGravestones(string dungeonId, List<GravestoneEntryDto> entries)
        {
            CachedDungeonGravestones bucket = FindDungeonBucket(dungeonId);
            if (bucket == null)
            {
                bucket = new CachedDungeonGravestones { dungeonId = dungeonId };
                _cache.dungeons.Insert(0, bucket);
                if (_cache.dungeons.Count > MaxCachedDungeons)
                {
                    _cache.dungeons.RemoveRange(MaxCachedDungeons, _cache.dungeons.Count - MaxCachedDungeons);
                }
            }

            bucket.gravestones.Clear();
            CopyUpTo(entries, bucket.gravestones, MaxGravestonesPerDungeon);
        }

        private static void CopyUpTo<T>(List<T> source, List<T> target, int maxCount)
        {
            int count = Math.Min(source.Count, maxCount);
            for (int i = 0; i < count; i++)
            {
                target.Add(source[i]);
            }
        }

        private AsyncSocialCacheFile LoadCache()
        {
            if (!File.Exists(_cachePath))
            {
                return new AsyncSocialCacheFile();
            }

            try
            {
                var info = new FileInfo(_cachePath);
                if (info.Length > MaxCacheBytes)
                {
                    return new AsyncSocialCacheFile();
                }

                string json = File.ReadAllText(_cachePath, Encoding.UTF8);
                if (string.IsNullOrWhiteSpace(json))
                {
                    return new AsyncSocialCacheFile();
                }

                AsyncSocialCacheFile parsed = JsonUtility.FromJson<AsyncSocialCacheFile>(json);
                if (parsed == null)
                {
                    return new AsyncSocialCacheFile();
                }
                if (parsed.seeds == null) parsed.seeds = new List<CachedSeedGhosts>();
                if (parsed.dungeons == null) parsed.dungeons = new List<CachedDungeonGravestones>();
                return parsed;
            }
            catch (Exception)
            {
                return new AsyncSocialCacheFile();
            }
        }

        private void SaveCache()
        {
            string dir = Path.GetDirectoryName(_cachePath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            string json = JsonUtility.ToJson(_cache);
            byte[] bytes = Encoding.UTF8.GetBytes(json);
            if (bytes.Length > MaxCacheBytes)
            {
                return;
            }

            string tmpPath = _cachePath + ".tmp";
            try
            {
                using (var fs = new FileStream(tmpPath, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    fs.Write(bytes, 0, bytes.Length);
                    fs.Flush(true);
                }

                if (File.Exists(_cachePath))
                {
                    try
                    {
                        File.Replace(tmpPath, _cachePath, null, true);
                    }
                    catch (Exception)
                    {
                        File.Delete(_cachePath);
                        File.Move(tmpPath, _cachePath);
                    }
                }
                else
                {
                    File.Move(tmpPath, _cachePath);
                }
            }
            catch (Exception)
            {
                try
                {
                    if (File.Exists(tmpPath))
                    {
                        File.Delete(tmpPath);
                    }
                }
                catch (Exception)
                {
                    // Best-effort cleanup.
                }
            }
        }
    }
}
