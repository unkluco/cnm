using System.Collections.Generic;
using LightSouls.Combat;
using LightSouls.Combat.Effects;
using LightSouls.Combat.UI;
using LightSouls.Common;
using LightSouls.Common.Localization;
using UnityEngine;
using UnityEngine.AI;

namespace LightSouls.Game.Gameplay
{
    /// <summary>
    /// World altar offering 1-of-3 Cursed Pacts after clearing normal combat rooms.
    /// </summary>
    public sealed class PactShrineController : MonoBehaviour, IInteractable
    {
        public const int InteractableLayer = 12;

        private int _seed;
        private bool _used;
        private Transform _crystal;
        private Renderer _crystalRenderer;
        private Material _pedestalMaterial;
        private Material _crystalMaterial;
        private ParticleSystem _aura;
        private Transform _labelTransform;
        private Vector3 _crystalBaseLocalPos;

        public string Prompt => LocalizationService.Get("pact.shrine.prompt", "Khế Ước");
        public bool IsUsed => _used;

        public bool CanInteract(GameObject interactor)
        {
            if (_used || BackButtonStack.HasOpenPanel || interactor == null)
            {
                return false;
            }

            PlayerController player = interactor.GetComponentInParent<PlayerController>();
            return player != null && !player.IsDead;
        }

        public void Interact(GameObject interactor)
        {
            if (!CanInteract(interactor))
            {
                return;
            }

            IReadOnlyList<CursedPactDefinition> offers = CursedPactCatalog.RollOffers(_seed, 3);
            if (offers.Count == 0)
            {
                MarkUsed();
                return;
            }

            PactChoiceOverlay overlay = PactChoiceOverlay.CreateOrFind();
            overlay.Open(offers, HandlePactSelected, HandlePactSkipped);
        }

        private void HandlePactSelected(CursedPactId id)
        {
            if (RunPactState.TryAddPact(id))
            {
                CursedPactDefinition def = CursedPactCatalog.Get(id);
                CombatToast.Show(def.GetLocalizedTitle());
                VfxFactory.Burst(transform.position + Vector3.up * 1.4f, DarkFantasyTheme.Gold, 22, 4.2f, 0.22f, 0.55f, 0.1f);
            }
            MarkUsed();
        }

        private void HandlePactSkipped()
        {
            MarkUsed();
        }

        private void MarkUsed()
        {
            _used = true;
            if (_crystalMaterial != null)
            {
                _crystalMaterial.color = new Color(0.28f, 0.28f, 0.32f, 1f);
            }
            else if (_crystalRenderer != null)
            {
                _crystalMaterial = _crystalRenderer.material;
                _crystalMaterial.color = new Color(0.28f, 0.28f, 0.32f, 1f);
            }
            if (_aura != null)
            {
                _aura.Stop(true, ParticleSystemStopBehavior.StopEmitting);
            }
            if (_labelTransform != null)
            {
                _labelTransform.gameObject.SetActive(false);
            }
        }

        private void OnDestroy()
        {
            if (_pedestalMaterial != null)
            {
                if (Application.isPlaying) Destroy(_pedestalMaterial);
                else DestroyImmediate(_pedestalMaterial);
                _pedestalMaterial = null;
            }
            if (_crystalMaterial != null)
            {
                if (Application.isPlaying) Destroy(_crystalMaterial);
                else DestroyImmediate(_crystalMaterial);
                _crystalMaterial = null;
            }
        }

        private void Update()
        {
            if (!_used && _crystal != null)
            {
                float bob = Mathf.Sin(Time.time * 2.4f) * 0.12f;
                _crystal.localPosition = _crystalBaseLocalPos + new Vector3(0f, bob, 0f);
                _crystal.Rotate(Vector3.up, 42f * Time.deltaTime, Space.Self);
            }

            if (_labelTransform != null && Camera.main != null)
            {
                _labelTransform.rotation = Quaternion.LookRotation(_labelTransform.position - Camera.main.transform.position, Vector3.up);
            }
        }

        public static PactShrineController SpawnInRoom(Bounds roomBounds, float floorY, Vector3 nearPosition, int seed)
        {
            Vector3 desired = nearPosition + new Vector3(2.2f, 0f, 1.4f);
            desired.x = Mathf.Clamp(desired.x, roomBounds.min.x + 1.4f, roomBounds.max.x - 1.4f);
            desired.z = Mathf.Clamp(desired.z, roomBounds.min.z + 1.4f, roomBounds.max.z - 1.4f);
            desired.y = floorY;

            if (NavMesh.SamplePosition(desired, out NavMeshHit hit, 3.5f, NavMesh.AllAreas))
            {
                desired = hit.position;
            }

            var root = new GameObject("PactShrine");
            root.transform.position = desired;
            int layer = LayerMask.NameToLayer("Interactable");
            root.layer = layer >= 0 ? layer : InteractableLayer;

            var trigger = root.AddComponent<SphereCollider>();
            trigger.isTrigger = true;
            trigger.radius = 2.0f;
            trigger.center = Vector3.up * 0.9f;

            // Stone altar base
            GameObject pedestal = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            pedestal.name = "AltarBase";
            pedestal.transform.SetParent(root.transform, false);
            pedestal.transform.localPosition = Vector3.up * 0.45f;
            pedestal.transform.localScale = new Vector3(1.1f, 0.45f, 1.1f);
            Collider pedCol = pedestal.GetComponent<Collider>();
            if (pedCol != null)
            {
                pedCol.enabled = false;
                Destroy(pedCol);
            }
            Renderer pedestalRenderer = pedestal.GetComponent<Renderer>();
            Material pedestalMaterial = null;
            if (pedestalRenderer != null)
            {
                pedestalMaterial = pedestalRenderer.material;
                pedestalMaterial.color = new Color(0.20f, 0.19f, 0.24f, 1f);
            }

            // Floating crystal
            GameObject crystal = GameObject.CreatePrimitive(PrimitiveType.Cube);
            crystal.name = "PactCrystal";
            crystal.transform.SetParent(root.transform, false);
            crystal.transform.localPosition = new Vector3(0f, 1.55f, 0f);
            crystal.transform.localRotation = Quaternion.Euler(45f, 0f, 45f);
            crystal.transform.localScale = new Vector3(0.42f, 0.42f, 0.42f);
            Collider crysCol = crystal.GetComponent<Collider>();
            if (crysCol != null)
            {
                crysCol.enabled = false;
                Destroy(crysCol);
            }
            Renderer crystalRenderer = crystal.GetComponent<Renderer>();
            Material crystalMaterial = null;
            if (crystalRenderer != null)
            {
                crystalMaterial = crystalRenderer.material;
                crystalMaterial.color = new Color(0.84f, 0.28f, 0.42f, 1f);
            }

            // World billboard label
            var labelGo = new GameObject("ShrineLabel", typeof(TextMesh));
            labelGo.transform.SetParent(root.transform, false);
            labelGo.transform.localPosition = new Vector3(0f, 2.35f, 0f);
            var textMesh = labelGo.GetComponent<TextMesh>();
            textMesh.text = LocalizationService.Get("pact.shrine.prompt", "Khế Ước");
            textMesh.fontSize = 36;
            textMesh.characterSize = 0.08f;
            textMesh.anchor = TextAnchor.MiddleCenter;
            textMesh.alignment = TextAlignment.Center;
            textMesh.color = DarkFantasyTheme.Gold;

            ParticleSystem aura = VfxFactory.Aura(
                root.transform,
                new Color(0.86f, 0.30f, 0.48f, 0.85f),
                12f,
                0.55f,
                Vector3.up * 1.45f,
                0.15f,
                0.8f,
                "VFX_PactShrine");

            var controller = root.AddComponent<PactShrineController>();
            controller._seed = seed;
            controller._crystal = crystal.transform;
            controller._crystalBaseLocalPos = crystal.transform.localPosition;
            controller._crystalRenderer = crystalRenderer;
            controller._pedestalMaterial = pedestalMaterial;
            controller._crystalMaterial = crystalMaterial;
            controller._aura = aura;
            controller._labelTransform = labelGo.transform;
            return controller;
        }
    }
}
