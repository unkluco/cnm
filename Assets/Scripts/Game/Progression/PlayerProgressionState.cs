using System;
using System.Collections.Generic;
using LightSouls.Combat.Runes;

namespace LightSouls.Game.Progression
{
    [Serializable]
    public sealed class RuneMasteryRecord
    {
        public string glyphId = string.Empty;
        public int castCount;
    }

    [Serializable]
    public sealed class DeviceProgressionCounter
    {
        public string deviceId = string.Empty;
        public int roomsCleared;
        public int bossesDefeated;
        public int dailyRunsCompleted;
        public List<RuneMasteryRecord> runeMastery = new List<RuneMasteryRecord>();
    }

    [Serializable]
    public sealed class PlayerProgressionState
    {
        public const int CurrentSchemaVersion = 1;
        public const int MaxMasteryLevel = 5;
        public const string LegacyDeviceId = "_legacy";

        public int schemaVersion = CurrentSchemaVersion;
        public string ownerPlayerId = string.Empty;
        public int progressionVersion;
        public int roomsCleared;
        public int bossesDefeated;
        public int dailyRunsCompleted;
        public List<RuneMasteryRecord> runeMastery = new List<RuneMasteryRecord>();
        public List<DeviceProgressionCounter> deviceCounters = new List<DeviceProgressionCounter>();
        public List<string> unlockedAchievementIds = new List<string>();
        public string updatedAtUtc = string.Empty;

        public static int ComputeMasteryLevel(int castCount)
        {
            if (castCount >= 75) return 5;
            if (castCount >= 35) return 4;
            if (castCount >= 15) return 3;
            if (castCount >= 5) return 2;
            if (castCount >= 1) return 1;
            return 0;
        }

        public int GetCastCount(string glyphId)
        {
            if (string.IsNullOrEmpty(glyphId) || runeMastery == null)
            {
                return 0;
            }

            for (int i = 0; i < runeMastery.Count; i++)
            {
                RuneMasteryRecord rec = runeMastery[i];
                if (rec != null && string.Equals(rec.glyphId, glyphId, StringComparison.OrdinalIgnoreCase))
                {
                    return Math.Max(0, rec.castCount);
                }
            }

            return 0;
        }

        public int GetTotalRuneCasts()
        {
            if (runeMastery == null)
            {
                return 0;
            }

            int total = 0;
            for (int i = 0; i < runeMastery.Count; i++)
            {
                RuneMasteryRecord rec = runeMastery[i];
                if (rec != null && rec.castCount > 0)
                {
                    total += rec.castCount;
                }
            }
            return total;
        }

        public void SetCastCount(string glyphId, int count)
        {
            if (string.IsNullOrWhiteSpace(glyphId))
            {
                return;
            }

            string normalized = glyphId.Trim().ToLowerInvariant();
            int safe = Math.Max(0, count);
            if (runeMastery == null)
            {
                runeMastery = new List<RuneMasteryRecord>();
            }

            for (int i = 0; i < runeMastery.Count; i++)
            {
                RuneMasteryRecord rec = runeMastery[i];
                if (rec != null && string.Equals(rec.glyphId, normalized, StringComparison.OrdinalIgnoreCase))
                {
                    rec.glyphId = normalized;
                    rec.castCount = safe;
                    return;
                }
            }

            runeMastery.Add(new RuneMasteryRecord { glyphId = normalized, castCount = safe });
        }

        public int IncrementRuneCast(RuneGlyph glyph)
        {
            string id = RuneGlyphs.Id(glyph);
            int next = GetCastCount(id) + 1;
            SetCastCount(id, next);
            return next;
        }

        public int IncrementDeviceRuneCast(string deviceId, RuneGlyph glyph)
        {
            LiftLegacyTotalsIntoDeviceCounters();
            DeviceProgressionCounter bucket = GetOrCreateDeviceCounter(deviceId);
            string id = RuneGlyphs.Id(glyph);
            SetCounterCastCount(bucket, id, GetCounterCastCount(bucket, id) + 1);
            RecomputeTotalsFromDeviceCounters();
            return GetCastCount(id);
        }

        public int IncrementDeviceRoomsCleared(string deviceId)
        {
            LiftLegacyTotalsIntoDeviceCounters();
            DeviceProgressionCounter bucket = GetOrCreateDeviceCounter(deviceId);
            bucket.roomsCleared = Math.Max(0, bucket.roomsCleared) + 1;
            RecomputeTotalsFromDeviceCounters();
            return roomsCleared;
        }

        public int IncrementDeviceBossesDefeated(string deviceId)
        {
            LiftLegacyTotalsIntoDeviceCounters();
            DeviceProgressionCounter bucket = GetOrCreateDeviceCounter(deviceId);
            bucket.bossesDefeated = Math.Max(0, bucket.bossesDefeated) + 1;
            RecomputeTotalsFromDeviceCounters();
            return bossesDefeated;
        }

        public int IncrementDeviceDailyRunsCompleted(string deviceId)
        {
            LiftLegacyTotalsIntoDeviceCounters();
            DeviceProgressionCounter bucket = GetOrCreateDeviceCounter(deviceId);
            bucket.dailyRunsCompleted = Math.Max(0, bucket.dailyRunsCompleted) + 1;
            RecomputeTotalsFromDeviceCounters();
            return dailyRunsCompleted;
        }

        public DeviceProgressionCounter GetOrCreateDeviceCounter(string deviceId)
        {
            string key = NormalizeDeviceId(deviceId);
            if (deviceCounters == null)
            {
                deviceCounters = new List<DeviceProgressionCounter>();
            }

            for (int i = 0; i < deviceCounters.Count; i++)
            {
                DeviceProgressionCounter existing = deviceCounters[i];
                if (existing != null && string.Equals(existing.deviceId, key, StringComparison.Ordinal))
                {
                    if (existing.runeMastery == null)
                    {
                        existing.runeMastery = new List<RuneMasteryRecord>();
                    }
                    return existing;
                }
            }

            var created = new DeviceProgressionCounter { deviceId = key };
            deviceCounters.Add(created);
            return created;
        }

        public void LiftLegacyTotalsIntoDeviceCounters()
        {
            if (deviceCounters == null)
            {
                deviceCounters = new List<DeviceProgressionCounter>();
            }
            if (runeMastery == null)
            {
                runeMastery = new List<RuneMasteryRecord>();
            }

            int sumRooms = 0;
            int sumBosses = 0;
            int sumDaily = 0;
            var glyphSums = new Dictionary<string, int>(StringComparer.Ordinal);

            for (int i = 0; i < deviceCounters.Count; i++)
            {
                DeviceProgressionCounter c = deviceCounters[i];
                if (c == null)
                {
                    continue;
                }
                c.deviceId = NormalizeDeviceId(c.deviceId);
                c.roomsCleared = Math.Max(0, c.roomsCleared);
                c.bossesDefeated = Math.Max(0, c.bossesDefeated);
                c.dailyRunsCompleted = Math.Max(0, c.dailyRunsCompleted);
                sumRooms += c.roomsCleared;
                sumBosses += c.bossesDefeated;
                sumDaily += c.dailyRunsCompleted;

                if (c.runeMastery != null)
                {
                    for (int j = 0; j < c.runeMastery.Count; j++)
                    {
                        RuneMasteryRecord rec = c.runeMastery[j];
                        if (rec == null || string.IsNullOrWhiteSpace(rec.glyphId))
                        {
                            continue;
                        }
                        string gid = rec.glyphId.Trim().ToLowerInvariant();
                        int val = Math.Max(0, rec.castCount);
                        glyphSums.TryGetValue(gid, out int cur);
                        glyphSums[gid] = cur + val;
                    }
                }
            }

            int roomDelta = Math.Max(0, roomsCleared) - sumRooms;
            int bossDelta = Math.Max(0, bossesDefeated) - sumBosses;
            int dailyDelta = Math.Max(0, dailyRunsCompleted) - sumDaily;

            if (roomDelta > 0 || bossDelta > 0 || dailyDelta > 0)
            {
                DeviceProgressionCounter legacy = GetOrCreateDeviceCounter(LegacyDeviceId);
                if (roomDelta > 0) legacy.roomsCleared += roomDelta;
                if (bossDelta > 0) legacy.bossesDefeated += bossDelta;
                if (dailyDelta > 0) legacy.dailyRunsCompleted += dailyDelta;
            }

            for (int i = 0; i < runeMastery.Count; i++)
            {
                RuneMasteryRecord rec = runeMastery[i];
                if (rec == null || string.IsNullOrWhiteSpace(rec.glyphId))
                {
                    continue;
                }
                string gid = rec.glyphId.Trim().ToLowerInvariant();
                glyphSums.TryGetValue(gid, out int sumGlyph);
                int delta = Math.Max(0, rec.castCount) - sumGlyph;
                if (delta > 0)
                {
                    DeviceProgressionCounter legacy = GetOrCreateDeviceCounter(LegacyDeviceId);
                    SetCounterCastCount(legacy, gid, GetCounterCastCount(legacy, gid) + delta);
                    glyphSums[gid] = sumGlyph + delta;
                }
            }

            RecomputeTotalsFromDeviceCounters();
        }

        public void RecomputeTotalsFromDeviceCounters()
        {
            int totalRooms = 0;
            int totalBosses = 0;
            int totalDaily = 0;
            var glyphTotals = new Dictionary<string, int>(StringComparer.Ordinal);

            if (deviceCounters != null)
            {
                for (int i = 0; i < deviceCounters.Count; i++)
                {
                    DeviceProgressionCounter c = deviceCounters[i];
                    if (c == null)
                    {
                        continue;
                    }
                    totalRooms += Math.Max(0, c.roomsCleared);
                    totalBosses += Math.Max(0, c.bossesDefeated);
                    totalDaily += Math.Max(0, c.dailyRunsCompleted);

                    if (c.runeMastery != null)
                    {
                        for (int j = 0; j < c.runeMastery.Count; j++)
                        {
                            RuneMasteryRecord rec = c.runeMastery[j];
                            if (rec == null || string.IsNullOrWhiteSpace(rec.glyphId))
                            {
                                continue;
                            }
                            string gid = rec.glyphId.Trim().ToLowerInvariant();
                            int val = Math.Max(0, rec.castCount);
                            glyphTotals.TryGetValue(gid, out int cur);
                            glyphTotals[gid] = cur + val;
                        }
                    }
                }
            }

            roomsCleared = totalRooms;
            bossesDefeated = totalBosses;
            dailyRunsCompleted = totalDaily;

            var sortedGlyphs = new List<string>(glyphTotals.Keys);
            sortedGlyphs.Sort(StringComparer.Ordinal);
            runeMastery = new List<RuneMasteryRecord>(sortedGlyphs.Count);
            for (int i = 0; i < sortedGlyphs.Count; i++)
            {
                string gid = sortedGlyphs[i];
                runeMastery.Add(new RuneMasteryRecord { glyphId = gid, castCount = glyphTotals[gid] });
            }
        }

        public bool HasAchievement(string id)
        {
            if (string.IsNullOrEmpty(id) || unlockedAchievementIds == null)
            {
                return false;
            }

            for (int i = 0; i < unlockedAchievementIds.Count; i++)
            {
                if (string.Equals(unlockedAchievementIds[i], id, StringComparison.Ordinal))
                {
                    return true;
                }
            }
            return false;
        }

        public bool AddAchievement(string id)
        {
            if (string.IsNullOrWhiteSpace(id) || HasAchievement(id))
            {
                return false;
            }

            if (unlockedAchievementIds == null)
            {
                unlockedAchievementIds = new List<string>();
            }
            unlockedAchievementIds.Add(id.Trim());
            return true;
        }

        public PlayerProgressionState Clone()
        {
            var copy = new PlayerProgressionState
            {
                schemaVersion = schemaVersion,
                ownerPlayerId = ownerPlayerId ?? string.Empty,
                progressionVersion = progressionVersion,
                roomsCleared = Math.Max(0, roomsCleared),
                bossesDefeated = Math.Max(0, bossesDefeated),
                dailyRunsCompleted = Math.Max(0, dailyRunsCompleted),
                updatedAtUtc = updatedAtUtc ?? string.Empty
            };

            if (runeMastery != null)
            {
                for (int i = 0; i < runeMastery.Count; i++)
                {
                    RuneMasteryRecord rec = runeMastery[i];
                    if (rec != null && !string.IsNullOrWhiteSpace(rec.glyphId))
                    {
                        copy.runeMastery.Add(new RuneMasteryRecord
                        {
                            glyphId = rec.glyphId.Trim().ToLowerInvariant(),
                            castCount = Math.Max(0, rec.castCount)
                        });
                    }
                }
            }

            if (deviceCounters != null)
            {
                for (int i = 0; i < deviceCounters.Count; i++)
                {
                    DeviceProgressionCounter c = deviceCounters[i];
                    if (c == null)
                    {
                        continue;
                    }
                    var clonedCounter = new DeviceProgressionCounter
                    {
                        deviceId = NormalizeDeviceId(c.deviceId),
                        roomsCleared = Math.Max(0, c.roomsCleared),
                        bossesDefeated = Math.Max(0, c.bossesDefeated),
                        dailyRunsCompleted = Math.Max(0, c.dailyRunsCompleted)
                    };
                    if (c.runeMastery != null)
                    {
                        for (int j = 0; j < c.runeMastery.Count; j++)
                        {
                            RuneMasteryRecord rec = c.runeMastery[j];
                            if (rec != null && !string.IsNullOrWhiteSpace(rec.glyphId))
                            {
                                clonedCounter.runeMastery.Add(new RuneMasteryRecord
                                {
                                    glyphId = rec.glyphId.Trim().ToLowerInvariant(),
                                    castCount = Math.Max(0, rec.castCount)
                                });
                            }
                        }
                    }
                    copy.deviceCounters.Add(clonedCounter);
                }
            }

            if (unlockedAchievementIds != null)
            {
                for (int i = 0; i < unlockedAchievementIds.Count; i++)
                {
                    copy.AddAchievement(unlockedAchievementIds[i]);
                }
            }

            return copy;
        }

        /// <summary>
        /// Per-device G-Counter merge: lifts legacy aggregates into "_legacy", takes max per deviceId,
        /// then recomputes totals as the sum across all devices (commutative, associative, idempotent).
        /// </summary>
        public static PlayerProgressionState MergeMonotonic(PlayerProgressionState a, PlayerProgressionState b)
        {
            string resolvedOwner = !string.IsNullOrWhiteSpace(a?.ownerPlayerId)
                ? a.ownerPlayerId
                : (b != null ? (b.ownerPlayerId ?? string.Empty) : string.Empty);

            var merged = new PlayerProgressionState
            {
                schemaVersion = CurrentSchemaVersion,
                ownerPlayerId = resolvedOwner,
                progressionVersion = Math.Max(a != null ? a.progressionVersion : 0, b != null ? b.progressionVersion : 0),
                updatedAtUtc = DateTime.UtcNow.ToString("O")
            };

            var byDevice = new Dictionary<string, DeviceProgressionCounter>(StringComparer.Ordinal);
            MergeDeviceCountersInto(byDevice, a);
            MergeDeviceCountersInto(byDevice, b);

            var sortedDevices = new List<string>(byDevice.Keys);
            sortedDevices.Sort(StringComparer.Ordinal);
            for (int i = 0; i < sortedDevices.Count; i++)
            {
                merged.deviceCounters.Add(byDevice[sortedDevices[i]]);
            }

            merged.RecomputeTotalsFromDeviceCounters();

            if (a != null && a.unlockedAchievementIds != null)
            {
                for (int i = 0; i < a.unlockedAchievementIds.Count; i++)
                {
                    merged.AddAchievement(a.unlockedAchievementIds[i]);
                }
            }

            if (b != null && b.unlockedAchievementIds != null)
            {
                for (int i = 0; i < b.unlockedAchievementIds.Count; i++)
                {
                    merged.AddAchievement(b.unlockedAchievementIds[i]);
                }
            }

            return merged;
        }

        private static void MergeDeviceCountersInto(
            Dictionary<string, DeviceProgressionCounter> target,
            PlayerProgressionState source)
        {
            if (source == null)
            {
                return;
            }

            PlayerProgressionState normalized = source.Clone();
            normalized.LiftLegacyTotalsIntoDeviceCounters();

            for (int i = 0; i < normalized.deviceCounters.Count; i++)
            {
                DeviceProgressionCounter src = normalized.deviceCounters[i];
                if (src == null)
                {
                    continue;
                }

                string devId = NormalizeDeviceId(src.deviceId);
                if (!target.TryGetValue(devId, out DeviceProgressionCounter dst))
                {
                    dst = new DeviceProgressionCounter { deviceId = devId };
                    target[devId] = dst;
                }

                dst.roomsCleared = Math.Max(dst.roomsCleared, Math.Max(0, src.roomsCleared));
                dst.bossesDefeated = Math.Max(dst.bossesDefeated, Math.Max(0, src.bossesDefeated));
                dst.dailyRunsCompleted = Math.Max(dst.dailyRunsCompleted, Math.Max(0, src.dailyRunsCompleted));

                if (src.runeMastery != null)
                {
                    for (int j = 0; j < src.runeMastery.Count; j++)
                    {
                        RuneMasteryRecord rec = src.runeMastery[j];
                        if (rec != null && !string.IsNullOrWhiteSpace(rec.glyphId))
                        {
                            string gid = rec.glyphId.Trim().ToLowerInvariant();
                            SetCounterCastCount(dst, gid, Math.Max(GetCounterCastCount(dst, gid), Math.Max(0, rec.castCount)));
                        }
                    }
                }
            }
        }

        private static string NormalizeDeviceId(string deviceId)
        {
            return string.IsNullOrWhiteSpace(deviceId) ? LegacyDeviceId : deviceId.Trim();
        }

        private static int GetCounterCastCount(DeviceProgressionCounter counter, string glyphId)
        {
            if (counter == null || counter.runeMastery == null || string.IsNullOrEmpty(glyphId))
            {
                return 0;
            }
            for (int i = 0; i < counter.runeMastery.Count; i++)
            {
                RuneMasteryRecord rec = counter.runeMastery[i];
                if (rec != null && string.Equals(rec.glyphId, glyphId, StringComparison.OrdinalIgnoreCase))
                {
                    return Math.Max(0, rec.castCount);
                }
            }
            return 0;
        }

        private static void SetCounterCastCount(DeviceProgressionCounter counter, string glyphId, int count)
        {
            if (counter.runeMastery == null)
            {
                counter.runeMastery = new List<RuneMasteryRecord>();
            }
            string normalized = glyphId.Trim().ToLowerInvariant();
            int safe = Math.Max(0, count);
            for (int i = 0; i < counter.runeMastery.Count; i++)
            {
                RuneMasteryRecord rec = counter.runeMastery[i];
                if (rec != null && string.Equals(rec.glyphId, normalized, StringComparison.OrdinalIgnoreCase))
                {
                    rec.glyphId = normalized;
                    rec.castCount = safe;
                    return;
                }
            }
            counter.runeMastery.Add(new RuneMasteryRecord { glyphId = normalized, castCount = safe });
        }
    }
}
