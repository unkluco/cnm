using System.Collections.Generic;
using LightSouls.Combat.Bosses;
using LightSouls.Combat.Runes;
using NUnit.Framework;
using UnityEngine;

namespace LightSouls.AR.Tests
{
    public class ARAerialBossRuneTests
    {
        private readonly List<GameObject> _created = new List<GameObject>();

        [TearDown]
        public void TearDown()
        {
            for (int i = _created.Count - 1; i >= 0; i--)
            {
                if (_created[i] != null)
                {
                    Object.DestroyImmediate(_created[i]);
                }
            }
            _created.Clear();
        }

        private GameObject Track(string name)
        {
            var go = new GameObject(name);
            _created.Add(go);
            return go;
        }

        [Test]
        public void ShowGlyph_PositionsAboveBossAndUpdatesBillboardAndHides()
        {
            GameObject camGo = Track("TestCamera");
            camGo.transform.position = new Vector3(0f, 6f, -8f);
            Camera cam = camGo.AddComponent<Camera>();

            GameObject bossGo = Track("TestARBoss");
            BossEnemy boss = bossGo.AddComponent<BossEnemy>();
            ARAerialBossRuneMarker marker = bossGo.AddComponent<ARAerialBossRuneMarker>();
            marker.BindBoss(boss, cam);

            Assert.IsFalse(marker.IsShowing);

            marker.ShowGlyph(RuneGlyph.Crescent, 1.25f);
            Assert.IsTrue(marker.IsShowing);
            Assert.AreEqual(RuneGlyph.Crescent, marker.ActiveGlyph);
            Assert.NotNull(marker.QuadTransform);
            Assert.IsTrue(marker.QuadTransform.gameObject.activeSelf);
            Assert.Greater(marker.QuadTransform.localPosition.y, boss.Definition.Height);

            var renderer = marker.QuadTransform.GetComponent<MeshRenderer>();
            Assert.NotNull(renderer);
            Assert.NotNull(renderer.sharedMaterial);
            Assert.AreSame(RuneGlyphs.Icon(RuneGlyph.Crescent), renderer.sharedMaterial.mainTexture);

            camGo.transform.position = new Vector3(7f, 7f, 3f);
            marker.UpdateBillboard(cam);
            Vector3 toCam = (cam.transform.position - marker.QuadTransform.position).normalized;
            Assert.Greater(Vector3.Dot(marker.QuadTransform.forward, toCam), 0.99f);

            marker.Hide();
            Assert.IsFalse(marker.IsShowing);
            Assert.IsFalse(marker.QuadTransform.gameObject.activeSelf);
        }

        [Test]
        public void ClashWindowEvents_OpenAndCloseMarker_AndDestroyCleansUp()
        {
            GameObject bossGo = Track("EventBoss");
            BossEnemy boss = bossGo.AddComponent<BossEnemy>();
            ARAerialBossRuneMarker marker = bossGo.AddComponent<ARAerialBossRuneMarker>();
            marker.BindBoss(boss);

            boss.OpenClashWindow(RuneGlyph.Ward, 1.25f);
            Assert.IsTrue(marker.IsShowing);
            Assert.AreEqual(RuneGlyph.Ward, marker.ActiveGlyph);

            Assert.IsTrue(boss.TryInterruptByClash(RuneGlyph.Ward, bossGo));
            Assert.IsFalse(marker.IsShowing);

            Assert.DoesNotThrow(() => Object.DestroyImmediate(marker));
        }
    }
}
