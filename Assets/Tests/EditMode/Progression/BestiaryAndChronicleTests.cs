using System;
using System.Collections.Generic;
using System.IO;
using LightSouls.Combat.Bosses;
using LightSouls.Combat.Enemies;
using LightSouls.Common.Localization;
using LightSouls.Game.Progression;
using NUnit.Framework;

namespace LightSouls.Progression.Tests
{
    public sealed class BestiaryAndChronicleTests
    {
        private string _tempDir;
        private string _storePath;

        [SetUp]
        public void SetUp()
        {
            _tempDir = Path.Combine(Path.GetTempPath(), "LightSoulsBestiaryTests_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_tempDir);
            _storePath = Path.Combine(_tempDir, "bestiary_codex.json");
            LocalizationService.ResetForTests();
        }

        [TearDown]
        public void TearDown()
        {
            LocalizationService.ResetForTests();
            if (Directory.Exists(_tempDir))
            {
                Directory.Delete(_tempDir, true);
            }
        }

        [Test]
        public void BestiaryCatalog_HasAllTenSpecialEnemiesAndFiveBosses()
        {
            Assert.AreEqual(15, BestiaryCatalog.AllEntries.Count);
            foreach (SpecialEnemyKind kind in Enum.GetValues(typeof(SpecialEnemyKind)))
            {
                Assert.NotNull(BestiaryCatalog.GetBySpecialEnemy(kind), "Missing special enemy: " + kind);
            }
            foreach (BossKind kind in Enum.GetValues(typeof(BossKind)))
            {
                Assert.NotNull(BestiaryCatalog.GetByBoss(kind), "Missing boss: " + kind);
            }
        }

        [Test]
        public void BestiaryTracker_UnlocksTiersProgressively_AndPersistsAtomically()
        {
            var events = new List<string>();
            var tracker = new BestiaryTracker(_storePath);
            tracker.EntryTierUnlocked += (id, tier) => events.Add(id + ":" + tier);

            Assert.AreEqual(BestiaryUnlockTier.Undiscovered, tracker.GetUnlockTier(BestiaryCatalog.IdFor(SpecialEnemyKind.Charger)));
            Assert.AreEqual(BestiaryUnlockTier.Encountered, tracker.RecordSpecialEnemyKill(SpecialEnemyKind.Charger));
            Assert.AreEqual(BestiaryUnlockTier.Encountered, tracker.RecordSpecialEnemyKill(SpecialEnemyKind.Charger));
            Assert.AreEqual(BestiaryUnlockTier.TacticsUnlocked, tracker.RecordSpecialEnemyKill(SpecialEnemyKind.Charger));
            for (int i = 0; i < 5; i++)
            {
                tracker.RecordSpecialEnemyKill(SpecialEnemyKind.Charger);
            }
            Assert.AreEqual(BestiaryUnlockTier.Mastered, tracker.GetUnlockTier(BestiaryCatalog.IdFor(SpecialEnemyKind.Charger)));

            Assert.AreEqual(BestiaryUnlockTier.Encountered, tracker.RecordBossKill(BossKind.Varkhan));
            Assert.AreEqual(BestiaryUnlockTier.TacticsUnlocked, tracker.RecordBossKill(BossKind.Varkhan));
            Assert.AreEqual(BestiaryUnlockTier.Mastered, tracker.RecordBossKill(BossKind.Varkhan));

            Assert.AreEqual(6, events.Count);
            Assert.AreEqual(2, tracker.GetDiscoveredCount());
            Assert.AreEqual(2, tracker.GetMasteredCount());
            Assert.IsFalse(File.Exists(_storePath + ".tmp"));

            var reloaded = new BestiaryTracker(_storePath);
            Assert.AreEqual(8, reloaded.GetKillCount(BestiaryCatalog.IdFor(SpecialEnemyKind.Charger)));
            Assert.AreEqual(3, reloaded.GetKillCount(BestiaryCatalog.IdFor(BossKind.Varkhan)));
        }

        [Test]
        public void BestiaryTracker_HandlesCorruptFile_AndUnknownIdsSafely()
        {
            File.WriteAllText(_storePath, "{not valid json!!!");
            var corrupt = new BestiaryTracker(_storePath);
            Assert.AreEqual(0, corrupt.GetDiscoveredCount());

            File.WriteAllText(_storePath, "{\"schemaVersion\":1,\"kills\":[{\"entryId\":\"future.unknown_monster\",\"killCount\":9},{\"entryId\":\"enemy.phantom\",\"killCount\":3}]}");
            var migrated = new BestiaryTracker(_storePath);
            Assert.AreEqual(9, migrated.GetKillCount("future.unknown_monster"));
            Assert.AreEqual(BestiaryUnlockTier.Undiscovered, migrated.GetUnlockTier("future.unknown_monster"));
            Assert.AreEqual(BestiaryUnlockTier.TacticsUnlocked, migrated.GetUnlockTier("enemy.phantom"));
        }

        [Test]
        public void RunChronicleBuilder_GradesSABC_AndRoundTripsShareCodeAndJson()
        {
            var sInput = new RunChronicleInput
            {
                Seed = 202610,
                UtcDay = "2026-12-27",
                IsDailyRun = true,
                Victory = true,
                DungeonId = "crypt",
                TotalRuneCasts = 20,
                PerfectInkCasts = 19,
                RuneClashSuccesses = 4,
                RuneClashAttempts = 4,
                BestFusionId = "vortex_cremation",
                BestFusionCount = 5,
                DefeatedBossIds = new List<string> { "varkhan", "nhalis" },
                CovenantIds = new List<string> { "blood_ink", "phantom_step" },
                Score = 4250,
                DurationSeconds = 185
            };
            RunChronicleData sRun = RunChronicleBuilder.Build(sInput);
            Assert.AreEqual("S", sRun.calligraphyGrade);
            Assert.GreaterOrEqual(sRun.gradeScore, 85);
            Assert.IsTrue(RunChronicleBuilder.TryParseShareCode(sRun.shareCode, out RunChronicleData parsedCode));
            Assert.AreEqual("S", parsedCode.calligraphyGrade);
            Assert.AreEqual(202610, parsedCode.seed);
            Assert.AreEqual("vortex_cremation", parsedCode.bestFusionId);
            Assert.AreEqual(5, parsedCode.bestFusionCount);
            Assert.AreEqual(4250, parsedCode.score);

            string json = RunChronicleBuilder.ToShareJson(sRun);
            Assert.IsTrue(RunChronicleBuilder.TryFromShareJson(json, out RunChronicleData parsedJson, out string err), err);
            Assert.AreEqual("S", parsedJson.calligraphyGrade);
            Assert.AreEqual(2, parsedJson.defeatedBossIds.Count);

            string gradeA = RunChronicleBuilder.EvaluateCalligraphyGrade(20, 15, 3, 4, 1, 2, 1, out int scoreA);
            Assert.AreEqual("A", gradeA);
            Assert.That(scoreA, Is.InRange(68, 84));

            string gradeB = RunChronicleBuilder.EvaluateCalligraphyGrade(20, 10, 2, 4, 1, 1, 0, out int scoreB);
            Assert.AreEqual("B", gradeB);
            Assert.That(scoreB, Is.InRange(48, 67));

            string gradeC = RunChronicleBuilder.EvaluateCalligraphyGrade(20, 2, 0, 3, 0, 0, 0, out int scoreC);
            Assert.AreEqual("C", gradeC);
            Assert.Less(scoreC, 48);

            LocalizationService.SetLanguage(AppLanguage.Vi, persist: false);
            StringAssert.Contains("Hạng Thư Pháp: S", RunChronicleBuilder.FormatLocalizedSummary(sRun));
            LocalizationService.SetLanguage(AppLanguage.En, persist: false);
            StringAssert.Contains("Calligraphy Grade: S", RunChronicleBuilder.FormatLocalizedSummary(sRun));
        }

        [Test]
        public void Localization_Wave10Keys_HaveFullViEnParityAndZeroDuplicates()
        {
            Dictionary<string, string> vi = LocalizationService.LoadTableRaw(AppLanguage.Vi, out int viDups);
            Dictionary<string, string> en = LocalizationService.LoadTableRaw(AppLanguage.En, out int enDups);
            Assert.AreEqual(0, viDups);
            Assert.AreEqual(0, enDups);
            Assert.AreEqual(vi.Count, en.Count);

            foreach (string key in vi.Keys)
            {
                Assert.IsTrue(en.ContainsKey(key), "Missing EN key: " + key);
            }
            foreach (BestiaryEntryDefinition entry in BestiaryCatalog.AllEntries)
            {
                Assert.IsTrue(vi.ContainsKey(entry.NameKey), "Missing VI key: " + entry.NameKey);
                Assert.IsTrue(vi.ContainsKey(entry.WeaknessKey), "Missing VI key: " + entry.WeaknessKey);
                Assert.IsTrue(vi.ContainsKey(entry.DodgeKey), "Missing VI key: " + entry.DodgeKey);
                Assert.IsTrue(vi.ContainsKey(entry.LoreKey), "Missing VI key: " + entry.LoreKey);
            }
        }
    }
}
