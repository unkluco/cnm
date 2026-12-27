using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using LightSouls.Combat.Enemies;
using LightSouls.Combat.UI;
using LightSouls.Common;
using LightSouls.Common.Localization;
using LightSouls.MapGeneration;
using UnityEngine;

namespace LightSouls.Game.Replay
{
    [Serializable]
    public sealed class FallenGravestoneRecord
    {
        public string gravestoneId = string.Empty;
        public string dungeonId = "crypt";
        public string epitaphCode = "ink_spent";
        public string causeCode = "enemy_swarm";
        public int floorDepth = 1;
        public int roomIndex;
        public float posX;
        public float posZ;
        public string dominantGlyph = "slash";
    }

    [Serializable]
    internal sealed class FallenGravestoneStoreFile
    {
        public int schemaVersion = 1;
        public List<FallenGravestoneRecord> records = new List<FallenGravestoneRecord>();
    }

    /// <summary>
    /// Bounded atomic JSON store for local Fallen Gravestone history (max 16 records, zero PII).
    /// </summary>
    public sealed class FallenGravestoneStore
    {
        public const int MaxRecords = 16;
        public const int MaxFileBytes = 16384;
        private const string DefaultFileName = "fallen_gravestones.json";

        private readonly string _storagePath;
        private FallenGravestoneStoreFile _data;

        public string StoragePath => _storagePath;
        public int Count => _data.records.Count;

        public FallenGravestoneStore(string storagePath = null)
        {
            _storagePath = string.IsNullOrWhiteSpace(storagePath)
                ? Path.Combine(Application.persistentDataPath, DefaultFileName)
                : storagePath;
            _data = Load();
        }

        public IReadOnlyList<FallenGravestoneRecord> GetRecords() => _data.records;

        public void RecordDeath(FallenGravestoneRecord record)
        {
            if (record == null)
            {
                return;
            }

            var sanitized = new FallenGravestoneRecord
            {
                gravestoneId = ClampToken(string.IsNullOrEmpty(record.gravestoneId) ? Guid.NewGuid().ToString("N") : record.gravestoneId, 32),
                dungeonId = ClampToken(string.IsNullOrEmpty(record.dungeonId) ? "crypt" : record.dungeonId, 48),
                epitaphCode = ClampToken(string.IsNullOrEmpty(record.epitaphCode) ? "ink_spent" : record.epitaphCode, 32),
                causeCode = ClampToken(string.IsNullOrEmpty(record.causeCode) ? "enemy_swarm" : record.causeCode, 32),
                floorDepth = Mathf.Clamp(record.floorDepth, 1, 999),
                roomIndex = Mathf.Clamp(record.roomIndex, 0, 256),
                posX = Mathf.Clamp(record.posX, -500f, 500f),
                posZ = Mathf.Clamp(record.posZ, -500f, 500f),
                dominantGlyph = ClampToken(string.IsNullOrEmpty(record.dominantGlyph) ? "slash" : record.dominantGlyph, 24)
            };

            _data.records.Insert(0, sanitized);
            if (_data.records.Count > MaxRecords)
            {
                _data.records.RemoveRange(MaxRecords, _data.records.Count - MaxRecords);
            }

            Save();
        }

        public FallenGravestoneRecord PickForDungeon(string dungeonId, int seed)
        {
            if (_data.records.Count == 0)
            {
                return null;
            }

            var matches = new List<FallenGravestoneRecord>(_data.records.Count);
            for (int i = 0; i < _data.records.Count; i++)
            {
                FallenGravestoneRecord rec = _data.records[i];
                if (rec != null && (string.IsNullOrEmpty(dungeonId) || string.Equals(rec.dungeonId, dungeonId, StringComparison.OrdinalIgnoreCase)))
                {
                    matches.Add(rec);
                }
            }

            List<FallenGravestoneRecord> pool = matches.Count > 0 ? matches : _data.records;
            int idx = Mathf.Abs(seed) % pool.Count;
            return pool[idx];
        }

        private FallenGravestoneStoreFile Load()
        {
            if (!File.Exists(_storagePath))
            {
                return new FallenGravestoneStoreFile();
            }

            try
            {
                var info = new FileInfo(_storagePath);
                if (info.Length > MaxFileBytes)
                {
                    return new FallenGravestoneStoreFile();
                }

                string json = File.ReadAllText(_storagePath, Encoding.UTF8);
                if (string.IsNullOrWhiteSpace(json))
                {
                    return new FallenGravestoneStoreFile();
                }

                FallenGravestoneStoreFile parsed = JsonUtility.FromJson<FallenGravestoneStoreFile>(json);
                if (parsed == null || parsed.records == null)
                {
                    return new FallenGravestoneStoreFile();
                }

                if (parsed.records.Count > MaxRecords)
                {
                    parsed.records.RemoveRange(MaxRecords, parsed.records.Count - MaxRecords);
                }
                return parsed;
            }
            catch (Exception)
            {
                return new FallenGravestoneStoreFile();
            }
        }

        private void Save()
        {
            string dir = Path.GetDirectoryName(_storagePath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            string json = JsonUtility.ToJson(_data);
            byte[] bytes = Encoding.UTF8.GetBytes(json);
            if (bytes.Length > MaxFileBytes)
            {
                return;
            }

            string tmpPath = _storagePath + ".tmp";
            try
            {
                using (var fs = new FileStream(tmpPath, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    fs.Write(bytes, 0, bytes.Length);
                    fs.Flush(true);
                }

                if (File.Exists(_storagePath))
                {
                    try
                    {
                        File.Replace(tmpPath, _storagePath, null, true);
                    }
                    catch (Exception)
                    {
                        File.Delete(_storagePath);
                        File.Move(tmpPath, _storagePath);
                    }
                }
                else
                {
                    File.Move(tmpPath, _storagePath);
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

        private static string ClampToken(string value, int maxLen)
        {
            if (string.IsNullOrEmpty(value))
            {
                return string.Empty;
            }
            string trimmed = value.Trim();
            return trimmed.Length > maxLen ? trimmed.Substring(0, maxLen) : trimmed;
        }
    }

    /// <summary>
    /// Spectral ally summoned by touching a Fallen Gravestone.
    /// Deliberately does NOT inherit EnemyBase, implement IDamageable, or register with EnemySpawner,
    /// so it can never jam RoomLifecycleController door locks.
    /// </summary>
    public sealed class SoulEchoAlly : MonoBehaviour
    {
        private const float ScanInterval = 0.35f;
        private const float AttackInterval = 0.9f;
        private const float AttackRange = 2.0f;
        private const float MoveSpeed = 4.6f;
        private const float AttackDamage = 14f;

        private float _remainingSeconds;
        private float _nextScanAt;
        private float _nextAttackAt;
        private EnemyBase _target;
        private RoomLifecycleController _boundRoomLifecycle;
        private Material _material;

        public float RemainingSeconds => _remainingSeconds;
        public bool IsActive => _remainingSeconds > 0f;
        public int AttacksPerformed { get; private set; }

        public void Initialize(float durationSeconds, RoomLifecycleController roomLifecycle)
        {
            _remainingSeconds = Mathf.Max(0.1f, durationSeconds);
            _boundRoomLifecycle = roomLifecycle;
            if (_boundRoomLifecycle != null)
            {
                _boundRoomLifecycle.OnRoomCleared += HandleRoomCleared;
            }
            BuildVisual();
        }

        private void OnDestroy()
        {
            if (_boundRoomLifecycle != null)
            {
                _boundRoomLifecycle.OnRoomCleared -= HandleRoomCleared;
                _boundRoomLifecycle = null;
            }
            if (_material != null)
            {
                SafeDestroy(_material);
                _material = null;
            }
        }

        private void Update()
        {
            Step(Time.deltaTime);
        }

        public void Step(float deltaTime)
        {
            if (deltaTime < 0f)
            {
                return;
            }

            _remainingSeconds -= deltaTime;
            if (_remainingSeconds <= 0f)
            {
                _remainingSeconds = 0f;
                CombatToast.Show(LocalizationService.Get("gravestone.expired_toast", "Tàn Hồn đã tan biến."));
                SafeDestroy(gameObject);
                return;
            }

            float now = Time.time;
            if (_target == null || _target.IsDead)
            {
                if (now >= _nextScanAt)
                {
                    _nextScanAt = now + ScanInterval;
                    _target = FindNearestAliveEnemy();
                }
            }

            if (_target == null)
            {
                return;
            }

            Vector3 toTarget = _target.transform.position - transform.position;
            toTarget.y = 0f;
            float dist = toTarget.magnitude;
            if (dist > AttackRange)
            {
                Vector3 dir = toTarget / dist;
                transform.position += dir * (MoveSpeed * deltaTime);
                transform.rotation = Quaternion.LookRotation(dir, Vector3.up);
            }
            else if (now >= _nextAttackAt)
            {
                _nextAttackAt = now + AttackInterval;
                AttacksPerformed++;
                var damageInfo = new DamageInfo(AttackDamage, gameObject, _target.transform.position + Vector3.up);
                _target.TakeDamage(damageInfo);
            }
        }

        private void HandleRoomCleared(RoomModule room)
        {
            _remainingSeconds = 0f;
            SafeDestroy(gameObject);
        }

        private EnemyBase FindNearestAliveEnemy()
        {
            EnemyBase[] enemies = FindObjectsByType<EnemyBase>();
            EnemyBase nearest = null;
            float bestDistSq = float.MaxValue;
            Vector3 myPos = transform.position;
            for (int i = 0; i < enemies.Length; i++)
            {
                EnemyBase candidate = enemies[i];
                if (candidate == null || candidate.IsDead)
                {
                    continue;
                }

                Vector3 diff = candidate.transform.position - myPos;
                diff.y = 0f;
                float distSq = diff.sqrMagnitude;
                if (distSq < bestDistSq)
                {
                    bestDistSq = distSq;
                    nearest = candidate;
                }
            }
            return nearest;
        }

        private static void SafeDestroy(UnityEngine.Object obj)
        {
            if (obj == null) return;
            if (Application.isPlaying) Destroy(obj);
            else DestroyImmediate(obj);
        }

        private void BuildVisual()
        {
            GameObject body = GameObject.CreatePrimitive(PrimitiveType.Capsule);
            body.name = "AllySpectralBody";
            body.transform.SetParent(transform, false);
            body.transform.localPosition = new Vector3(0f, 0.9f, 0f);
            body.transform.localScale = new Vector3(0.45f, 0.75f, 0.45f);

            Collider col = body.GetComponent<Collider>();
            if (col != null)
            {
                col.enabled = false;
                SafeDestroy(col);
            }

            Shader shader = Shader.Find("Sprites/Default");
            if (shader == null)
            {
                shader = Shader.Find("Standard");
            }
            _material = new Material(shader);
            _material.color = new Color(0.58f, 0.94f, 0.85f, 0.55f);
            Renderer r = body.GetComponent<Renderer>();
            if (r != null)
            {
                r.sharedMaterial = _material;
                r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            }
        }
    }

    /// <summary>
    /// Places at most one Fallen Gravestone per combat room. Interacting summons a 15s Soul Echo Ally
    /// that fights alongside the player without ever affecting EnemySpawner or locking room doors.
    /// </summary>
    public sealed class FallenGravestoneController : MonoBehaviour, IInteractable
    {
        public const int InteractableLayer = 12;
        public const float DefaultSummonDurationSeconds = 15f;

        private static readonly Dictionary<RoomModule, FallenGravestoneController> RoomGravestones =
            new Dictionary<RoomModule, FallenGravestoneController>();

        private RoomModule _boundRoom;
        private RoomLifecycleController _boundRoomLifecycle;
        private FallenGravestoneRecord _record;
        private float _summonDurationSeconds = DefaultSummonDurationSeconds;
        private bool _activated;
        private SoulEchoAlly _activeAlly;
        private Material _stoneMaterial;
        private Material _runeBandMaterial;

        public string Prompt => LocalizationService.Get("gravestone.prompt", "Chạm Bi Mộ Tàn Hồn");
        public bool IsActivated => _activated;
        public FallenGravestoneRecord Record => _record;
        public SoulEchoAlly ActiveAlly => _activeAlly;
        public bool IsSummonActive => _activeAlly != null && _activeAlly.IsActive;
        public float RemainingSummonSeconds => _activeAlly != null ? _activeAlly.RemainingSeconds : 0f;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStaticRegistry()
        {
            RoomGravestones.Clear();
        }

        public static FallenGravestoneController GetForRoom(RoomModule room)
        {
            if (room == null)
            {
                return null;
            }
            return RoomGravestones.TryGetValue(room, out FallenGravestoneController existing) && existing != null
                ? existing
                : null;
        }

        public static FallenGravestoneController TrySpawnInRoom(
            RoomModule room,
            FallenGravestoneRecord record,
            float summonDurationSeconds = DefaultSummonDurationSeconds)
        {
            if (room == null)
            {
                return null;
            }

            if (RoomGravestones.TryGetValue(room, out FallenGravestoneController existing) && existing != null)
            {
                return null;
            }

            Bounds bounds = room.GetCurrentWorldBounds();
            Vector3 desired = record != null
                ? new Vector3(record.posX, bounds.min.y, record.posZ)
                : bounds.center;
            desired.x = Mathf.Clamp(desired.x, bounds.min.x + 1.5f, bounds.max.x - 1.5f);
            desired.z = Mathf.Clamp(desired.z, bounds.min.z + 1.5f, bounds.max.z - 1.5f);
            desired.y = bounds.min.y;

            var go = new GameObject("FallenGravestone");
            go.transform.position = desired;
            int layer = LayerMask.NameToLayer("Interactable");
            go.layer = layer >= 0 ? layer : InteractableLayer;

            var trigger = go.AddComponent<SphereCollider>();
            trigger.isTrigger = true;
            trigger.radius = 2.0f;
            trigger.center = Vector3.up * 0.8f;

            var controller = go.AddComponent<FallenGravestoneController>();
            controller._boundRoom = room;
            controller._boundRoomLifecycle = room.LifecycleController;
            controller._record = record ?? new FallenGravestoneRecord();
            controller._summonDurationSeconds = Mathf.Max(0.5f, summonDurationSeconds);
            controller.BuildVisual();

            RoomGravestones[room] = controller;
            return controller;
        }

        public bool CanInteract(GameObject interactor)
        {
            return !_activated && interactor != null;
        }

        public void Interact(GameObject interactor)
        {
            if (!CanInteract(interactor))
            {
                return;
            }

            _activated = true;
            if (_runeBandMaterial != null)
            {
                _runeBandMaterial.color = new Color(0.28f, 0.32f, 0.36f, 0.5f);
            }

            Vector3 spawnPos = transform.position + transform.forward * 1.1f;
            var allyGo = new GameObject("SoulEchoAlly");
            allyGo.transform.position = spawnPos;
            _activeAlly = allyGo.AddComponent<SoulEchoAlly>();
            _activeAlly.Initialize(_summonDurationSeconds, _boundRoomLifecycle);

            CombatToast.Show(LocalizationService.Get("gravestone.summoned_toast", "Tàn Hồn đã tỉnh giấc sát cánh 15 giây!"));
        }

        private void OnDestroy()
        {
            if (_boundRoom != null &&
                RoomGravestones.TryGetValue(_boundRoom, out FallenGravestoneController current) &&
                current == this)
            {
                RoomGravestones.Remove(_boundRoom);
            }
            _boundRoom = null;

            if (_stoneMaterial != null)
            {
                SafeDestroy(_stoneMaterial);
                _stoneMaterial = null;
            }
            if (_runeBandMaterial != null)
            {
                SafeDestroy(_runeBandMaterial);
                _runeBandMaterial = null;
            }
        }

        private static void SafeDestroy(UnityEngine.Object obj)
        {
            if (obj == null) return;
            if (Application.isPlaying) Destroy(obj);
            else DestroyImmediate(obj);
        }

        private void BuildVisual()
        {
            GameObject stone = GameObject.CreatePrimitive(PrimitiveType.Cube);
            stone.name = "Monolith";
            stone.transform.SetParent(transform, false);
            stone.transform.localPosition = new Vector3(0f, 0.65f, 0f);
            stone.transform.localScale = new Vector3(0.55f, 1.3f, 0.24f);
            Collider stoneCol = stone.GetComponent<Collider>();
            if (stoneCol != null)
            {
                stoneCol.enabled = false;
                SafeDestroy(stoneCol);
            }
            Shader shader = Shader.Find("Sprites/Default");
            if (shader == null)
            {
                shader = Shader.Find("Standard");
            }
            _stoneMaterial = new Material(shader);
            _stoneMaterial.color = new Color(0.24f, 0.26f, 0.30f, 1f);
            Renderer stoneRenderer = stone.GetComponent<Renderer>();
            if (stoneRenderer != null)
            {
                stoneRenderer.sharedMaterial = _stoneMaterial;
            }

            GameObject band = GameObject.CreatePrimitive(PrimitiveType.Cube);
            band.name = "SpectralRuneBand";
            band.transform.SetParent(transform, false);
            band.transform.localPosition = new Vector3(0f, 0.85f, 0.13f);
            band.transform.localScale = new Vector3(0.28f, 0.42f, 0.04f);
            Collider bandCol = band.GetComponent<Collider>();
            if (bandCol != null)
            {
                bandCol.enabled = false;
                SafeDestroy(bandCol);
            }

            _runeBandMaterial = new Material(shader);
            _runeBandMaterial.color = new Color(0.42f, 0.90f, 1.0f, 0.88f);
            Renderer bandRenderer = band.GetComponent<Renderer>();
            if (bandRenderer != null)
            {
                bandRenderer.sharedMaterial = _runeBandMaterial;
            }
        }
    }
}
