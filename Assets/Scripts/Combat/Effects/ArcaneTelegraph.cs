using UnityEngine;

namespace LightSouls.Combat.Effects
{
    public enum TelegraphStyle { Danger, Blessing, Aim, Impact }
    public enum TelegraphShape { Circle, Lane, Annulus, Sector }

    /// <summary>
    /// Animated, non-blocking warning surface. The thin outline is the exact gameplay radius/width;
    /// the inner runes and travelling charge line only communicate the existing wind-up.
    /// </summary>
    public sealed class ArcaneTelegraph : MonoBehaviour
    {
        private const float SurfaceHeight = .08f;
        private static readonly Color DangerEdge = new Color(1f, .28f, .13f, 1f);
        private static readonly System.Collections.Generic.List<ArcaneTelegraph> ActiveTelegraphs = new System.Collections.Generic.List<ArcaneTelegraph>(16);
        public static System.Collections.Generic.IReadOnlyList<ArcaneTelegraph> Active => ActiveTelegraphs;
        private LineRenderer outline, innerOutline;
        private MeshRenderer surface;
        private MaterialPropertyBlock properties;
        private Transform owner;
        private bool followsOwnerLife;
        private bool timed;
        private bool clipArena, suppressOutline, suppressInnerOutline;
        private Vector4 clipBounds;
        private float startTime, duration, opacity = 1f;
        private Color accent;
        private CombatVfxElement element;

        public TelegraphShape Shape { get; private set; }
        public TelegraphStyle Style { get; private set; }
        public float Radius { get; private set; }
        public float HalfWidth { get; private set; }
        public float Length { get; private set; }
        public float InnerRadius { get; private set; }
        public float SectorAngle { get; private set; }
        public float Progress { get; private set; }
        public bool IsVisible => surface != null && surface.enabled;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatic() => ActiveTelegraphs.Clear();

        private void OnEnable()
        {
            if (!ActiveTelegraphs.Contains(this)) ActiveTelegraphs.Add(this);
        }

        private void OnDisable()
        {
            ActiveTelegraphs.Remove(this);
        }

        public static ArcaneTelegraph Circle(string name, Vector3 center, float radius, Color color,
            float windup, CombatVfxElement element = CombatVfxElement.Steel, TelegraphStyle style = TelegraphStyle.Danger,
            Transform owner = null, Transform parent = null)
        {
            var marker = Create(name, color, windup, element, style, owner, parent);
            marker.Shape = TelegraphShape.Circle;
            marker.SetCircle(center, radius);
            marker.Render();
            return marker;
        }

        public static ArcaneTelegraph Lane(string name, Vector3 start, Vector3 end, float halfWidth, Color color,
            float windup, CombatVfxElement element = CombatVfxElement.Steel, Transform owner = null, TelegraphStyle style = TelegraphStyle.Danger)
        {
            var marker = Create(name, color, windup, element, style, owner, null);
            marker.Shape = TelegraphShape.Lane;
            marker.SetLane(start, end, halfWidth);
            marker.Render();
            return marker;
        }

        public static ArcaneTelegraph Annulus(string name, Vector3 center, float innerRadius, float outerRadius, Color color,
            float windup, CombatVfxElement element, Transform owner = null, TelegraphStyle style = TelegraphStyle.Danger)
        {
            var marker = Create(name,color,windup,element,style,owner,null);
            marker.SetCircle(center,outerRadius);
            marker.Shape = TelegraphShape.Annulus;
            marker.InnerRadius = Mathf.Clamp(innerRadius,.01f,marker.Radius-.01f);
            marker.innerOutline = GroundCombatMarker.Create("SafeInnerEdge",marker.transform);
            marker.innerOutline.transform.localPosition = Vector3.zero;
            GroundCombatMarker.Circle(marker.innerOutline,marker.InnerRadius,.055f,marker.OutlineColor());
            marker.Render();
            return marker;
        }

        public static ArcaneTelegraph Sector(string name, Vector3 center, Vector3 direction, float radius, float angle, Color color,
            float windup, CombatVfxElement element, Transform owner = null, TelegraphStyle style = TelegraphStyle.Danger)
        {
            var marker = Create(name,color,windup,element,style,owner,null);
            marker.Shape = TelegraphShape.Sector;
            marker.Radius = Mathf.Max(.01f,radius);
            marker.SectorAngle = Mathf.Clamp(angle,1f,359f);
            direction.y=0;
            if(direction.sqrMagnitude<.001f)direction=Vector3.forward;
            marker.transform.SetPositionAndRotation(center+Vector3.up*SurfaceHeight,Quaternion.LookRotation(direction,Vector3.up));
            marker.surface.transform.localScale=new Vector3(marker.Radius*2,1,marker.Radius*2);
            const int segments=44;
            marker.outline.loop=true;
            marker.outline.widthMultiplier=.055f;
            marker.outline.positionCount=segments+2;
            marker.outline.SetPosition(0,Vector3.zero);
            for(int i=0;i<=segments;i++)
            {
                float a=Mathf.Lerp(-marker.SectorAngle*.5f,marker.SectorAngle*.5f,i/(float)segments)*Mathf.Deg2Rad;
                marker.outline.SetPosition(i+1,new Vector3(Mathf.Sin(a)*marker.Radius,0,Mathf.Cos(a)*marker.Radius));
            }
            marker.Render();
            return marker;
        }

        private static ArcaneTelegraph Create(string name, Color color, float windup, CombatVfxElement element,
            TelegraphStyle style, Transform owner, Transform parent)
        {
            // Retain the precise line renderer (including the existing aim contract) as a fine luminous rim.
            var line = GroundCombatMarker.Create(name, parent);
            var marker = line.gameObject.AddComponent<ArcaneTelegraph>();
            marker.outline = line;
            marker.owner = owner;
            marker.followsOwnerLife = owner != null;
            marker.accent = color;
            marker.Style = style;
            marker.element = element;
            marker.timed = windup > 0f;
            marker.duration = Mathf.Max(.05f, windup);
            marker.startTime = Time.time;
            marker.properties = new MaterialPropertyBlock();
            var plane = new GameObject("Art_ArcaneGlyph");
            plane.transform.SetParent(line.transform, false);
            plane.transform.localPosition = Vector3.up * .005f;
            marker.surface = ArcaneVfxMaterials.AddSurface(plane, ArcaneVfxMaterials.Plane, ArcaneVfxMaterials.Glyph);
            return marker;
        }

        public void SetCircle(Vector3 center, float radius)
        {
            Shape = TelegraphShape.Circle;
            transform.position = center + Vector3.up * SurfaceHeight;
            float newRadius = Mathf.Max(.01f, radius);
            if (!Mathf.Approximately(Radius, newRadius) || outline.positionCount == 0)
                GroundCombatMarker.Circle(outline, newRadius, Style == TelegraphStyle.Aim ? .035f : .05f, OutlineColor());
            Radius = newRadius;
            surface.transform.localPosition = Vector3.up * .005f;
            surface.transform.localRotation = Quaternion.identity;
            surface.transform.localScale = new Vector3(Radius * 2f, 1f, Radius * 2f);
        }

        public void SetLane(Vector3 start, Vector3 end, float halfWidth)
        {
            Shape = TelegraphShape.Lane;
            HalfWidth = Mathf.Max(.01f, halfWidth);
            Vector3 delta = end - start; delta.y = 0f;
            Length = delta.magnitude;
            Vector3 forward = Length > .01f ? delta / Length : Vector3.forward;
            // A blocked charge can have a zero-length destination. Retain its small endpoint, not an invalid mesh.
            Vector3 side = Vector3.Cross(Vector3.up, forward) * HalfWidth;
            transform.SetPositionAndRotation(start + Vector3.up * SurfaceHeight, Quaternion.identity);
            outline.loop = true;
            outline.widthMultiplier = Mathf.Min(.045f, HalfWidth * .22f);
            outline.positionCount = 4;
            outline.SetPosition(0, -side); outline.SetPosition(1, side);
            outline.SetPosition(2, delta + side); outline.SetPosition(3, delta - side);
            surface.transform.localPosition = delta * .5f + Vector3.up * .005f;
            surface.transform.localRotation = Quaternion.LookRotation(forward, Vector3.up);
            surface.transform.localScale = new Vector3(HalfWidth * 2f, 1f, Mathf.Max(.015f, Length));
        }

        public void SetProgress(float progress)
        {
            Progress = Mathf.Clamp01(progress);
            Render();
        }

        public void SetOpacity(float value)
        {
            opacity = Mathf.Clamp01(value);
            Render();
        }

        public void SetVisible(bool visible)
        {
            if (outline != null) outline.enabled = visible && !suppressOutline;
            if (innerOutline != null) innerOutline.enabled = visible && !suppressInnerOutline;
            if (surface != null) surface.enabled = visible;
        }

        /// <summary>Boss domains end at the room itself. Clip the shader and hide only line loops that cross the boundary.</summary>
        public void ClipToArena(Bounds arena)
        {
            clipArena=true;clipBounds=new Vector4(arena.min.x,arena.min.z,arena.max.x,arena.max.z);
            suppressOutline=CrossesBounds(outline);suppressInnerOutline=CrossesBounds(innerOutline);
            SetVisible(IsVisible);Render();
        }

        private bool CrossesBounds(LineRenderer line)
        {
            if(line==null)return false;
            for(int i=0;i<line.positionCount;i++)
            {
                Vector3 p=line.transform.TransformPoint(line.GetPosition(i));
                if(p.x<clipBounds.x || p.z<clipBounds.y || p.x>clipBounds.z || p.z>clipBounds.w)return true;
            }
            return false;
        }

        public void Remove()
        {
            SetVisible(false);
            if (Application.isPlaying) Destroy(gameObject);
            else DestroyImmediate(gameObject);
        }

        private void Update()
        {
            if (followsOwnerLife && (owner == null || !owner.gameObject.activeInHierarchy)) { Remove(); return; }
            if (!timed) return;
            float elapsed = Time.time - startTime;
            SetProgress(elapsed / duration);
            // Explicit owner cleanup normally happens at resolution. This is a guard against interrupted casts.
            if (elapsed > duration + .18f) Remove();
        }

        private Color OutlineColor()
        {
            Color color = Style == TelegraphStyle.Danger ? Color.Lerp(DangerEdge, accent, .18f) : accent;
            color.a = opacity * (Style == TelegraphStyle.Aim ? .34f : .64f) * accent.a;
            return color;
        }

        private void Render()
        {
            if (surface == null) return;
            properties.SetColor("_Accent", accent);
            properties.SetFloat("_Progress", Progress);
            properties.SetFloat("_Opacity", opacity);
            properties.SetFloat("_Style", (float)Style);
            properties.SetFloat("_Shape", (float)Shape);
            properties.SetFloat("_Element", (float)element);
            properties.SetFloat("_InnerRatio", Radius>0f? InnerRadius/Radius:0f);
            properties.SetFloat("_SectorRadians", SectorAngle*.5f*Mathf.Deg2Rad);
            properties.SetFloat("_ClipArena",clipArena?1f:0f);
            properties.SetVector("_ClipBounds",clipBounds);
            surface.SetPropertyBlock(properties);
            GroundCombatMarker.Tint(outline, OutlineColor());
            if(innerOutline!=null)GroundCombatMarker.Tint(innerOutline,OutlineColor());
        }
    }
}
