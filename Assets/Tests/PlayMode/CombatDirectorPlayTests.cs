using System.Collections;
using System.Collections.Generic;
using LightSouls.Combat.Director;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace LightSouls.Stability.Tests
{
    public class CombatDirectorPlayTests
    {
        private readonly List<GameObject> _created = new List<GameObject>();

        [UnityTearDown]
        public IEnumerator TearDown()
        {
            for (int i = 0; i < _created.Count; i++)
            {
                if (_created[i] != null)
                {
                    Object.Destroy(_created[i]);
                }
            }
            _created.Clear();
            yield return null;
        }

        private GameObject Track(GameObject go)
        {
            _created.Add(go);
            return go;
        }

        [UnityTest]
        public IEnumerator DirectorRegistersAdaptersHandsOffTokensAndCleansUpOnDestroy()
        {
            var targetGo = Track(new GameObject("TestTarget"));
            targetGo.transform.position = Vector3.zero;

            var directorGo = Track(new GameObject("CombatDirector"));
            var director = directorGo.AddComponent<CombatDirector>();
            director.SetConfig(new CombatDirectorConfig
            {
                MaxTokenBudget = 2,
                DefaultLeaseSeconds = 0.25f,
                UnitCooldownSeconds = 0.2f,
                InnerRingRadius = 2.0f,
                OuterRingRadius = 4.0f,
                SlotCount = 8,
                ObstacleLayerMask = 0
            });
            director.SetTarget(targetGo.transform);

            var adapters = new DirectedEnemyAdapter[4];
            for (int i = 0; i < adapters.Length; i++)
            {
                float angle = i * Mathf.PI * 0.5f;
                var go = Track(new GameObject("Adapter_" + i));
                go.transform.position = new Vector3(Mathf.Cos(angle) * 2.5f, 0f, Mathf.Sin(angle) * 2.5f);
                var adapter = go.AddComponent<DirectedEnemyAdapter>();
                adapter.ConfigureRole(CombatRole.MeleeFodder);
                adapter.SetDirector(director);
                adapters[i] = adapter;
            }

            yield return null;

            Assert.AreEqual(4, director.RegisteredCount);
            Assert.LessOrEqual(director.UsedTokenBudget, 2);
            Assert.AreEqual(2, director.ActiveLeaseCount);

            var firstHolders = new HashSet<int>();
            for (int i = 0; i < adapters.Length; i++)
            {
                if (adapters[i].HasToken) firstHolders.Add(adapters[i].AgentId);
            }
            Assert.AreEqual(2, firstHolders.Count);

            // Wait across frames until leases expire and hand off to waiting adapters.
            float deadline = Time.time + 1.5f;
            int handedOffCount = 0;
            while (Time.time < deadline && handedOffCount == 0)
            {
                yield return null;
                Assert.LessOrEqual(director.UsedTokenBudget, 2);
                for (int i = 0; i < adapters.Length; i++)
                {
                    if (adapters[i].HasToken && !firstHolders.Contains(adapters[i].AgentId))
                    {
                        handedOffCount++;
                    }
                }
            }
            Assert.Greater(handedOffCount, 0, "Tokens should hand off to waiting adapters after lease expiry.");

            // Destroy an adapter holding a token and confirm immediate cleanup + zero exceptions.
            DirectedEnemyAdapter doomed = null;
            for (int i = 0; i < adapters.Length; i++)
            {
                if (adapters[i].HasToken)
                {
                    doomed = adapters[i];
                    break;
                }
            }
            Assert.NotNull(doomed);
            int doomedId = doomed.AgentId;
            Object.Destroy(doomed.gameObject);
            yield return null;

            Assert.AreEqual(3, director.RegisteredCount);
            Assert.IsFalse(director.TokenPool.HasActiveToken(doomedId));
            Assert.LessOrEqual(director.UsedTokenBudget, 2);
        }

        [UnityTest]
        public IEnumerator DisabledAdapterUnregistersAndAbortsActiveToken()
        {
            var targetGo = Track(new GameObject("Target"));
            var directorGo = Track(new GameObject("Director"));
            var director = directorGo.AddComponent<CombatDirector>();
            director.SetConfig(new CombatDirectorConfig
            {
                MaxTokenBudget = 1,
                DefaultLeaseSeconds = 5f,
                UnitCooldownSeconds = 0.5f,
                ObstacleLayerMask = 0
            });
            director.SetTarget(targetGo.transform);

            var adapterGo = Track(new GameObject("SingleAdapter"));
            adapterGo.transform.position = new Vector3(1.5f, 0f, 0f);
            var adapter = adapterGo.AddComponent<DirectedEnemyAdapter>();
            adapter.ConfigureRole(CombatRole.MeleeFodder);
            adapter.SetDirector(director);

            yield return null;

            Assert.AreEqual(1, director.RegisteredCount);
            Assert.IsTrue(adapter.HasToken);
            Assert.AreEqual(1, director.UsedTokenBudget);

            adapterGo.SetActive(false);
            yield return null;

            Assert.AreEqual(0, director.RegisteredCount);
            Assert.AreEqual(0, director.ActiveLeaseCount);
            Assert.AreEqual(0, director.UsedTokenBudget);
            Assert.IsFalse(adapter.HasToken);
        }
    }
}
