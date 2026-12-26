using System;
using System.Collections.Generic;
using System.Text;
using UnityEngine;
using UnityEngine.Rendering;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif

/// <summary>
/// Banco de pruebas con "pie virtual". Permite elegir:
///  - pie (derecho / izquierdo) y zona del pie (empeine, interior, exterior, punta, talón…),
///    cada una con su restitución, fricción, masa efectiva y gesto típico;
///  - el punto exacto de contacto sobre el balón, haciendo clic en el selector circular.
/// Muestra en la vista Game la superficie del pie, la trayectoria predicha, las trazas reales
/// de los últimos tiros y las métricas de cada golpe (velocidad, efecto, curva).
/// Teclas: Espacio = patear, R = reiniciar balón, C = limpiar trazas.
/// </summary>
public class BallKickTester : MonoBehaviour
{
    public enum FootSide { Derecho, Izquierdo }

    [Serializable]
    public class FootZone
    {
        public string name = "Zona";
        public Color color = Color.white;
        [Tooltip("m/s del pie en el impacto")] public float footSpeed = 20f;
        [Tooltip("Grados (pie derecho); positivo = hacia la derecha")] public float yaw;
        [Tooltip("Grados; positivo = hacia arriba")] public float pitch;
        [Tooltip("Punto de contacto típico sobre el balón en metros (pie derecho, visto desde atrás)")] public Vector2 contactOffset;
        [Range(0f, 1f)] public float restitution = 0.5f;
        [Tooltip("Fricción pie–balón: más alta = más efecto")] public float friction = 0.5f;
        [Tooltip("kg — masa efectiva del segmento en el impacto")] public float effectiveMass = 2f;
        [Tooltip("El pie se mueve hacia atrás (taconazo)")] public bool backward;

        public FootZone() { }
        public FootZone(string name, Color color, float speed, float yaw, float pitch, Vector2 offset,
                        float e, float mu, float mass, bool backward = false)
        {
            this.name = name; this.color = color; footSpeed = speed; this.yaw = yaw; this.pitch = pitch;
            contactOffset = offset; restitution = e; friction = mu; effectiveMass = mass; this.backward = backward;
        }
    }

    public BallPhysics ball;

    [Header("Zonas del pie (valores iniciales aproximados, ajustables)")]
    public FootZone[] zones =
    {
        new FootZone("Empeine",          new Color(1f, 0.85f, 0.2f), 21f,   0f,  7f, new Vector2(0f, -0.015f),      0.50f, 0.5f, 2.5f),
        new FootZone("Interior",         new Color(0.3f, 0.8f, 1f),  18f,  12f, 17f, new Vector2(0.035f, -0.015f),  0.45f, 0.7f, 2.0f),
        new FootZone("Empeine interior", new Color(0.4f, 1f, 0.5f),  19f,   8f, 22f, new Vector2(0.025f, -0.04f),   0.50f, 0.6f, 2.3f),
        new FootZone("Exterior",         new Color(1f, 0.45f, 0.8f), 17f, -12f, 14f, new Vector2(-0.035f, -0.015f), 0.45f, 0.6f, 2.0f),
        new FootZone("Punta",            new Color(1f, 0.4f, 0.3f),  17f,   0f,  6f, new Vector2(0f, -0.01f),       0.60f, 0.3f, 3.0f),
        new FootZone("Talón",            new Color(0.75f, 0.6f, 1f),  7f,   0f,  5f, Vector2.zero,                  0.40f, 0.4f, 2.0f, true),
    };

    [Header("Golpe actual")]
    public FootSide foot = FootSide.Derecho;
    public int zoneIndex = 0;
    public float footSpeed = 21f;
    public float yaw = 0f, pitch = 7f;
    public Vector2 contactOffset = new Vector2(0f, -0.015f);
    public bool compareAllZones = false;

    [Header("Visualización")]
    [Min(1)] public int maxTrails = 8;

    const float MaxOffsetFraction = 0.9f;
    const int PreviewPoints = 200;
    const float PickerSize = 150f;

    struct StrikeData { public Vector3 normal, footVelocity, contactPoint; }

    class Shot
    {
        public string zone;
        public Color color;
        public LineRenderer line;
        public readonly List<Vector3> points = new List<Vector3>();
        public Vector3 origin, dir, right;
        public float speed, launchAngle, backspin, sidespin, gyro, maxHeight, time;
        public bool airborne, landed, finished;
        public float carry, carryLateral, restDistance, restLateral;
    }

    readonly List<Shot> shots = new List<Shot>();
    Shot current;

    Material lineMaterial;
    LineRenderer predictionLine, footArrow;
    LineRenderer[] compareLines;
    GameObject footPatch;
    Material footPatchMaterial;
    readonly Vector3[] predictBuffer = new Vector3[PreviewPoints];
    readonly Vector3[] lineBuffer = new Vector3[PreviewPoints + 1];

    Texture2D pickerTexture, dotTexture;
    Vector2 scroll;
    string[] zoneNames;
    static readonly string[] FootNames = { "Pie derecho", "Pie izquierdo" };

    // ───────────────────────────── Ciclo de vida ─────────────────────────────

    void Start()
    {
        Shader lineShader = Shader.Find("Sprites/Default");
        if (lineShader == null) lineShader = Shader.Find("Universal Render Pipeline/Unlit");
        if (lineShader == null) lineShader = Shader.Find("Unlit/Color");
        lineMaterial = new Material(lineShader);
        predictionLine = NewLine("Prediccion", Color.white, 0.04f);
        footArrow = NewLine("VelocidadPie", Color.white, 1f);
        footArrow.widthCurve = new AnimationCurve(new Keyframe(0f, 0.005f), new Keyframe(1f, 0.035f));
        footArrow.positionCount = 2;

        compareLines = new LineRenderer[zones.Length];
        for (int i = 0; i < zones.Length; i++)
            compareLines[i] = NewLine("Comparar_" + zones[i].name, zones[i].color, 0.025f);

        footPatch = GameObject.CreatePrimitive(PrimitiveType.Cube);
        Destroy(footPatch.GetComponent<Collider>());
        footPatch.name = "SuperficiePie";
        footPatch.transform.SetParent(transform, false);
        footPatch.transform.localScale = new Vector3(0.10f, 0.06f, 0.012f);
        footPatchMaterial = new Material(lineMaterial);
        var patchRenderer = footPatch.GetComponent<Renderer>();
        patchRenderer.sharedMaterial = footPatchMaterial;
        patchRenderer.shadowCastingMode = ShadowCastingMode.Off;

        zoneNames = new string[zones.Length];
        for (int i = 0; i < zones.Length; i++) zoneNames[i] = zones[i].name;

        pickerTexture = MakePickerTexture(128);
        dotTexture = MakeDotTexture(16);

        zoneIndex = Mathf.Clamp(zoneIndex, 0, zones.Length - 1);
        ApplyZonePreset(zoneIndex);
        ResetBall();
    }

    void Update()
    {
        if (ball == null) return;
        HandleKeys();
        BallPhysics.State s = ball.CurrentState;
        bool atRest = s.velocity.sqrMagnitude < 0.0025f && s.angularVelocity.sqrMagnitude < 0.04f;
        UpdatePreviews(s, atRest);
        TrackShot(s);
    }

    void HandleKeys()
    {
#if ENABLE_INPUT_SYSTEM
        Keyboard kb = Keyboard.current;
        if (kb == null) return;
        if (kb.spaceKey.wasPressedThisFrame) Kick();
        if (kb.rKey.wasPressedThisFrame) ResetBall();
        if (kb.cKey.wasPressedThisFrame) ClearTrails();
#elif ENABLE_LEGACY_INPUT_MANAGER
        if (Input.GetKeyDown(KeyCode.Space)) Kick();
        if (Input.GetKeyDown(KeyCode.R)) ResetBall();
        if (Input.GetKeyDown(KeyCode.C)) ClearTrails();
#endif
    }

    // ───────────────────────────── Acciones ─────────────────────────────

    public void Kick()
    {
        FootZone z = zones[zoneIndex];
        StrikeData k = ComputeStrike(z, footSpeed, yaw, pitch, contactOffset, ball.CurrentState.position);
        ball.Strike(k.normal, k.footVelocity, z.effectiveMass, z.restitution, z.friction);
        BeginShot(z, ball.CurrentState);
    }

    public void ResetBall()
    {
        FinishCurrent();
        Vector3 p = transform.position;
        ball.Teleport(new Vector3(p.x, ball.groundHeight + ball.radius, p.z));
    }

    public void ClearTrails()
    {
        foreach (Shot s in shots) if (s.line != null) Destroy(s.line.gameObject);
        shots.Clear();
        current = null;
    }

    public void ApplyZonePreset(int index)
    {
        zoneIndex = index;
        FootZone z = zones[index];
        footSpeed = z.footSpeed;
        yaw = MirrorYaw(z.yaw);
        pitch = z.pitch;
        contactOffset = MirrorOffset(z.contactOffset);
    }

    float MirrorYaw(float y) => foot == FootSide.Izquierdo ? -y : y;
    Vector2 MirrorOffset(Vector2 o) => foot == FootSide.Izquierdo ? new Vector2(-o.x, o.y) : o;

    // ───────────────────────────── Física del golpe ─────────────────────────────

    StrikeData ComputeStrike(FootZone z, float speed, float yawDeg, float pitchDeg, Vector2 offset, Vector3 ballCenter)
    {
        // El marco del golpe mira hacia donde se mueve el pie; en el taconazo, hacia atrás
        float yawTotal = yawDeg + (z.backward ? 180f : 0f);
        Quaternion aim = transform.rotation * Quaternion.Euler(-pitchDeg, yawTotal, 0f);
        Vector3 fwd = aim * Vector3.forward, right = aim * Vector3.right, up = aim * Vector3.up;

        float r = ball.radius;
        Vector2 o = Vector2.ClampMagnitude(offset, r * MaxOffsetFraction);
        float depth = Mathf.Sqrt(r * r - o.sqrMagnitude);
        Vector3 contactFromCenter = -fwd * depth + right * o.x + up * o.y;

        return new StrikeData
        {
            normal = -contactFromCenter / r,          // del punto de contacto hacia el centro
            footVelocity = fwd * speed,
            contactPoint = ballCenter + contactFromCenter
        };
    }

    BallPhysics.State AfterStrike(BallPhysics.State s, FootZone z, StrikeData k)
    {
        ball.ResolveContact(ref s, k.normal, k.footVelocity, 1f / Mathf.Max(0.01f, z.effectiveMass),
                            z.restitution, z.friction, 0f);
        return s;
    }

    // ───────────────────────────── Visualización ─────────────────────────────

    void UpdatePreviews(BallPhysics.State s, bool show)
    {
        FootZone z = zones[zoneIndex];
        StrikeData k = ComputeStrike(z, footSpeed, yaw, pitch, contactOffset, s.position);

        predictionLine.enabled = show;
        footArrow.enabled = show;
        footPatch.SetActive(show);

        if (show)
        {
            DrawPrediction(predictionLine, s, z, k, z.color);

            footPatchMaterial.color = z.color;
            Vector3 hint = Mathf.Abs(k.normal.y) > 0.95f ? transform.forward : Vector3.up;
            footPatch.transform.SetPositionAndRotation(k.contactPoint - k.normal * 0.008f,
                                                       Quaternion.LookRotation(k.normal, hint));

            Vector3 dir = k.footVelocity.normalized;
            footArrow.startColor = footArrow.endColor = z.color;
            footArrow.SetPosition(0, k.contactPoint - dir * (0.2f + footSpeed * 0.03f));
            footArrow.SetPosition(1, k.contactPoint - dir * 0.02f);
        }

        for (int i = 0; i < zones.Length; i++)
        {
            bool on = show && compareAllZones && i != zoneIndex;
            compareLines[i].enabled = on;
            if (!on) continue;
            FootZone zi = zones[i];
            StrikeData ki = ComputeStrike(zi, zi.footSpeed, MirrorYaw(zi.yaw), zi.pitch, MirrorOffset(zi.contactOffset), s.position);
            DrawPrediction(compareLines[i], s, zi, ki, zi.color);
        }
    }

    void DrawPrediction(LineRenderer line, BallPhysics.State s, FootZone z, StrikeData k, Color color)
    {
        ball.PredictTrajectory(AfterStrike(s, z, k), predictBuffer);
        lineBuffer[0] = s.position;
        Array.Copy(predictBuffer, 0, lineBuffer, 1, PreviewPoints);
        line.positionCount = lineBuffer.Length;
        line.SetPositions(lineBuffer);
        line.startColor = line.endColor = color;
    }

    LineRenderer NewLine(string name, Color color, float width)
    {
        var go = new GameObject(name);
        go.transform.SetParent(transform, false);
        var lr = go.AddComponent<LineRenderer>();
        lr.sharedMaterial = lineMaterial;
        lr.useWorldSpace = true;
        lr.widthMultiplier = width;
        lr.startColor = lr.endColor = color;
        lr.numCapVertices = 2;
        lr.shadowCastingMode = ShadowCastingMode.Off;
        lr.receiveShadows = false;
        lr.positionCount = 0;
        return lr;
    }

    // ───────────────────────────── Seguimiento de tiros ─────────────────────────────

    void BeginShot(FootZone z, BallPhysics.State s)
    {
        FinishCurrent();
        var shot = new Shot { zone = z.name, color = z.color, origin = s.position };

        Vector3 v = s.velocity;
        Vector3 vh = new Vector3(v.x, 0f, v.z);
        shot.dir = vh.sqrMagnitude > 1e-6f ? vh.normalized : transform.forward;
        shot.right = Vector3.Cross(Vector3.up, shot.dir);
        shot.speed = v.magnitude;
        shot.launchAngle = shot.speed > 0.01f ? Mathf.Asin(Mathf.Clamp(v.y / shot.speed, -1f, 1f)) * Mathf.Rad2Deg : 0f;

        const float toRev = 1f / (2f * Mathf.PI);
        shot.backspin = -Vector3.Dot(s.angularVelocity, shot.right) * toRev;   // + = hacia atrás (eleva)
        shot.sidespin = Vector3.Dot(s.angularVelocity, Vector3.up) * toRev;    // − = curva a la izquierda
        shot.gyro = Vector3.Dot(s.angularVelocity, shot.dir) * toRev;          // sobre el eje de vuelo: no curva

        shot.line = NewLine("Traza_" + z.name, z.color, 0.05f);
        shot.points.Add(s.position);

        shots.Add(shot);
        while (shots.Count > maxTrails)
        {
            if (shots[0].line != null) Destroy(shots[0].line.gameObject);
            shots.RemoveAt(0);
        }
        current = shot;
    }

    void TrackShot(BallPhysics.State s)
    {
        if (current == null || current.finished) return;
        Shot sh = current;
        sh.time += Time.deltaTime;

        if ((s.position - sh.points[sh.points.Count - 1]).sqrMagnitude > 0.0025f)
        {
            sh.points.Add(s.position);
            sh.line.positionCount = sh.points.Count;
            sh.line.SetPosition(sh.points.Count - 1, s.position);
            if (sh.points.Count == 2) sh.line.SetPosition(0, sh.points[0]);
        }

        float height = s.position.y - ball.groundHeight - ball.radius;
        sh.maxHeight = Mathf.Max(sh.maxHeight, height);
        if (height > 0.02f) sh.airborne = true;

        Vector3 rel = s.position - sh.origin;
        if (sh.airborne && !sh.landed && s.grounded)
        {
            sh.landed = true;
            sh.carry = Vector3.Dot(rel, sh.dir);
            sh.carryLateral = Vector3.Dot(rel, sh.right);
        }

        if ((sh.time > 0.2f && s.velocity.sqrMagnitude < 0.0025f) || sh.time > 20f)
            FinishCurrent();
    }

    void FinishCurrent()
    {
        if (current == null || current.finished) return;
        Vector3 rel = ball.CurrentState.position - current.origin;
        current.restDistance = Vector3.Dot(rel, current.dir);
        current.restLateral = Vector3.Dot(rel, current.right);
        current.finished = true;
    }

    // ───────────────────────────── Interfaz ─────────────────────────────

    void OnGUI()
    {
        if (ball == null) return;
        if (zoneNames == null)
        {
            GUI.Label(new Rect(10, 10, 400, 40), "El banco de pruebas no pudo iniciarse: revisa la consola.");
            return;
        }

        GUILayout.BeginArea(new Rect(10, 10, 330, Screen.height - 20), GUI.skin.box);

        // Acciones siempre visibles, fuera del área con scroll
        GUILayout.BeginHorizontal();
        if (GUILayout.Button("Patear [Espacio]", GUILayout.Height(28))) Kick();
        if (GUILayout.Button("Reiniciar [R]", GUILayout.Height(28))) ResetBall();
        if (GUILayout.Button("Limpiar [C]", GUILayout.Height(28))) ClearTrails();
        GUILayout.EndHorizontal();
        GUILayout.Space(4);

        scroll = GUILayout.BeginScrollView(scroll);

        int f = GUILayout.Toolbar((int)foot, FootNames);
        if (f != (int)foot)
        {
            foot = (FootSide)f;
            yaw = -yaw;                                          // espejar el golpe actual
            contactOffset = new Vector2(-contactOffset.x, contactOffset.y);
        }

        GUILayout.Space(4);
        GUILayout.Label("Zona del pie");
        int zi = GUILayout.SelectionGrid(zoneIndex, zoneNames, 3);
        if (zi != zoneIndex) ApplyZonePreset(zi);
        FootZone z = zones[zoneIndex];
        GUILayout.Label($"e = {z.restitution:F2}   μ = {z.friction:F2}   masa = {z.effectiveMass:F1} kg");

        GUILayout.Space(4);
        DrawContactPicker(z);

        footSpeed = Slider("Velocidad del pie", footSpeed, 2f, 30f, $"{footSpeed:F1} m/s");
        yaw = Slider("Dirección horizontal", yaw, -45f, 45f, $"{yaw:F0}°");
        pitch = Slider("Elevación del pie", pitch, -10f, 50f, $"{pitch:F0}°");
        if (GUILayout.Button("Restaurar valores de la zona")) ApplyZonePreset(zoneIndex);

        GUILayout.Space(6);
        compareAllZones = GUILayout.Toggle(compareAllZones, " Comparar todas las zonas (trayectorias predichas)");
        if (compareAllZones) DrawLegend();

        GUILayout.Space(6);
        if (shots.Count > 0)
        {
            GUILayout.Label("Último golpe");
            GUILayout.Label(Describe(shots[shots.Count - 1]));
        }
        if (shots.Count > 1)
        {
            GUILayout.Label("Historial (trazas en pantalla)");
            for (int i = shots.Count - 1; i >= 0; i--) DrawHistoryRow(shots[i]);
        }

        GUILayout.EndScrollView();
        GUILayout.EndArea();
    }

    void DrawContactPicker(FootZone z)
    {
        GUILayout.Label("Punto de contacto en el balón\n(visto desde atrás, en la dirección del golpe)");
        GUILayout.BeginHorizontal();
        GUILayout.FlexibleSpace();
        Rect r = GUILayoutUtility.GetRect(PickerSize, PickerSize, GUILayout.Width(PickerSize), GUILayout.Height(PickerSize));
        GUILayout.FlexibleSpace();
        GUILayout.EndHorizontal();

        GUI.DrawTexture(r, pickerTexture);
        float R = r.width * 0.5f;
        Event e = Event.current;
        if ((e.type == EventType.MouseDown || e.type == EventType.MouseDrag) && e.button == 0 && r.Contains(e.mousePosition))
        {
            Vector2 d = Vector2.ClampMagnitude((e.mousePosition - r.center) / R, MaxOffsetFraction);
            contactOffset = new Vector2(d.x, -d.y) * ball.radius;
            e.Use();
        }

        Vector2 m = r.center + new Vector2(contactOffset.x, -contactOffset.y) / ball.radius * R;
        Color prev = GUI.color;
        GUI.color = z.color;
        GUI.DrawTexture(new Rect(m.x - 7f, m.y - 7f, 14f, 14f), dotTexture);
        GUI.color = prev;

        GUILayout.Label($"{DescribeOffset(contactOffset)}   ({contactOffset.x * 100f:F1}, {contactOffset.y * 100f:F1}) cm");
    }

    void DrawLegend()
    {
        for (int i = 0; i < zones.Length; i++)
        {
            GUILayout.BeginHorizontal();
            Swatch(zones[i].color);
            GUILayout.Label(zones[i].name + (i == zoneIndex ? "  (actual)" : ""));
            GUILayout.EndHorizontal();
        }
    }

    void DrawHistoryRow(Shot s)
    {
        GUILayout.BeginHorizontal();
        Swatch(s.color);
        string curve = s.landed ? $", curva {Side(s.carryLateral)}" : "";
        GUILayout.Label($"{s.zone}: {s.speed * 3.6f:F0} km/h{curve}");
        GUILayout.EndHorizontal();
    }

    void Swatch(Color c)
    {
        Rect r = GUILayoutUtility.GetRect(14f, 14f, GUILayout.Width(14f), GUILayout.Height(14f));
        r.y += 3f;
        Color prev = GUI.color;
        GUI.color = c;
        GUI.DrawTexture(r, Texture2D.whiteTexture);
        GUI.color = prev;
    }

    static float Slider(string label, float value, float min, float max, string display)
    {
        GUILayout.Label($"{label}: {display}");
        return GUILayout.HorizontalSlider(value, min, max);
    }

    static string DescribeOffset(Vector2 o)
    {
        const float t = 0.015f;
        string v = o.y > t ? "Arriba" : o.y < -t ? "Abajo" : "Medio";
        string h = o.x > t ? "derecha" : o.x < -t ? "izquierda" : "centro";
        return $"{v} · {h}";
    }

    static string Side(float x) =>
        Mathf.Abs(x) < 0.05f ? "0 m" : $"{Mathf.Abs(x):F1} m a la {(x < 0f ? "izquierda" : "derecha")}";

    static string Describe(Shot s)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Zona: {s.zone}");
        sb.AppendLine($"Salida: {s.speed * 3.6f:F0} km/h, ángulo {s.launchAngle:F1}°");

        string back = Mathf.Abs(s.backspin) < 0.1f ? "sin efecto vertical"
                    : s.backspin > 0f ? $"{s.backspin:F1} rev/s hacia atrás (sostiene)"
                                      : $"{-s.backspin:F1} rev/s liftado (cae)";
        sb.AppendLine($"Efecto vertical: {back}");

        string side = Mathf.Abs(s.sidespin) < 0.1f ? "sin efecto lateral"
                    : $"{Mathf.Abs(s.sidespin):F1} rev/s, curva a la {(s.sidespin < 0f ? "izquierda" : "derecha")}";
        sb.AppendLine($"Efecto lateral: {side}");
        sb.AppendLine($"Giro sobre el eje de vuelo: {Mathf.Abs(s.gyro):F1} rev/s (no curva)");

        if (s.landed) sb.AppendLine($"Vuelo: {s.carry:F1} m, altura máx. {s.maxHeight:F1} m, curva {Side(s.carryLateral)}");
        else if (!s.airborne && s.finished) sb.AppendLine("Rasante: no despegó del césped");
        else if (!s.finished) sb.AppendLine("En movimiento…");
        if (s.finished) sb.Append($"Se detuvo a {s.restDistance:F1} m, desvío {Side(s.restLateral)}");
        return sb.ToString();
    }

    // ───────────────────────────── Texturas de la interfaz ─────────────────────────────

    static Texture2D MakePickerTexture(int size)
    {
        var tex = new Texture2D(size, size, TextureFormat.RGBA32, false) { filterMode = FilterMode.Bilinear };
        float c = (size - 1) * 0.5f, R = size * 0.5f - 1f;
        var fill = new Color(0.92f, 0.92f, 0.92f, 0.95f);
        var line = new Color(0.35f, 0.35f, 0.35f, 1f);
        var limit = new Color(0.7f, 0.7f, 0.7f, 1f);
        for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                float dx = x - c, dy = y - c, d = Mathf.Sqrt(dx * dx + dy * dy);
                Color col = Color.clear;
                if (d <= R)
                {
                    col = fill;
                    if (Mathf.Abs(dx) < 0.6f || Mathf.Abs(dy) < 0.6f) col = line;          // cruz central
                    if (Mathf.Abs(d - R * MaxOffsetFraction) < 0.6f) col = limit;           // límite de contacto
                    if (d > R - 1.5f) col = line;                                           // borde
                }
                tex.SetPixel(x, y, col);
            }
        tex.Apply();
        return tex;
    }

    static Texture2D MakeDotTexture(int size)
    {
        var tex = new Texture2D(size, size, TextureFormat.RGBA32, false);
        float c = (size - 1) * 0.5f, R = size * 0.5f;
        for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                float d = Vector2.Distance(new Vector2(x, y), new Vector2(c, c));
                Color col = d < R - 3f ? Color.white : d < R - 1f ? Color.black : Color.clear;
                tex.SetPixel(x, y, col);
            }
        tex.Apply();
        return tex;
    }
}
