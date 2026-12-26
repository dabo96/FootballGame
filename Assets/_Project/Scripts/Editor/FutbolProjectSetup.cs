using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;

/// <summary>
/// Menú "Fútbol" en la barra del editor:
///  1. Configurar proyecto: carpetas, capas, matriz de colisiones y paso de física.
///  2. Escena de prueba de tiro: cancha 105×68, porterías reglamentarias, balón y banco de pruebas.
///  3. Escena de conducción: la misma cancha con un jugador virtual que conduce el balón.
/// Medidas según las Reglas de Juego (IFAB).
/// </summary>
public static class FutbolProjectSetup
{
    const string Root = "Assets/_Project";

    // Cancha (eje Z = largo, eje X = ancho, origen en el centro)
    const float FieldLength = 105f, FieldWidth = 68f, LineWidth = 0.12f;
    const float PenaltyAreaDepth = 16.5f, PenaltyAreaWidth = 40.32f;
    const float GoalAreaDepth = 5.5f, GoalAreaWidth = 18.32f;
    const float PenaltySpotDistance = 11f, CircleRadius = 9.15f, CornerRadius = 1f;

    // Portería (medidas interiores)
    const float GoalWidth = 7.32f, GoalHeight = 2.44f, PostDiameter = 0.12f, NetDepth = 2f;

    static readonly string[] Folders =
        { "Scripts/Physics", "Scripts/Gameplay", "Scripts/Debug", "Scripts/Editor",
          "Scenes", "Prefabs", "Materials", "Textures", "Models", "Animations", "Audio" };

    // ───────────────────────────── 1. Proyecto ─────────────────────────────

    [MenuItem("Fútbol/1. Configurar proyecto", priority = 1)]
    public static void ConfigureProject()
    {
        EnsureFolders();

        int ball = EnsureLayer("Ball");
        EnsureLayer("Ground");
        EnsureLayer("Goal");
        EnsureLayer("Player");

        // El balón no participa en la simulación de PhysX: solo en consultas (OverlapCapsule / ComputePenetration)
        if (ball >= 0)
            for (int i = 0; i < 32; i++) Physics.IgnoreLayerCollision(ball, i, true);

        SaveTimeSettings();   // 100 Hz; el balón hace además 8 subpasos internos
        Physics.gravity = new Vector3(0f, -9.81f, 0f);

        TuningAssetSetup.EnsureAssets();
        AssetDatabase.SaveAssets();
        Debug.Log("Fútbol: proyecto configurado. Revisa Project Settings > Time (Fixed Timestep = 0.01) " +
                  "y Project Settings > Physics (la fila 'Ball' de la matriz debe quedar desmarcada).");
    }

    /// <summary>
    /// Asignar Time.fixedDeltaTime en el editor solo cambia el valor en memoria: si no se marca el TimeManager
    /// como modificado, Unity no lo guarda y al reabrir el proyecto vuelve a 0.02.
    /// </summary>
    public static void SaveTimeSettings()
    {
        SimulationSettings.Apply();
        Object[] timeManager = AssetDatabase.LoadAllAssetsAtPath("ProjectSettings/TimeManager.asset");
        if (timeManager.Length > 0 && timeManager[0] != null) EditorUtility.SetDirty(timeManager[0]);
        AssetDatabase.SaveAssets();
    }

    static void EnsureFolders()
    {
        foreach (string f in Folders) Directory.CreateDirectory(Path.Combine(Root, f));
        AssetDatabase.Refresh();
    }

    static int EnsureLayer(string name)
    {
        int existing = LayerMask.NameToLayer(name);
        if (existing >= 0) return existing;

        var tagManager = new SerializedObject(AssetDatabase.LoadAllAssetsAtPath("ProjectSettings/TagManager.asset")[0]);
        SerializedProperty layers = tagManager.FindProperty("layers");
        for (int i = 8; i < layers.arraySize; i++)
        {
            SerializedProperty slot = layers.GetArrayElementAtIndex(i);
            if (!string.IsNullOrEmpty(slot.stringValue)) continue;
            slot.stringValue = name;
            tagManager.ApplyModifiedProperties();
            return i;
        }
        Debug.LogError($"Fútbol: no hay capas libres para '{name}'.");
        return -1;
    }

    // ───────────────────────────── 2. Escena ─────────────────────────────

    [MenuItem("Fútbol/2. Crear escena de prueba de tiro", priority = 2)]
    public static void CreateTestScene() => CreateScene("PruebaFisicas", dribble: false);

    [MenuItem("Fútbol/3. Crear escena de conducción", priority = 3)]
    public static void CreateDribbleScene() => CreateScene("PruebaConduccion", dribble: true);

    static void CreateScene(string sceneName, bool dribble)
    {
        if (LayerMask.NameToLayer("Ball") < 0) ConfigureProject();
        if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
        EnsureFolders();

        var scene = EditorSceneManager.NewScene(NewSceneSetup.DefaultGameObjects, NewSceneMode.Single);

        Material grass = GetMaterial("Cesped", new Color(0.17f, 0.42f, 0.15f), 0.1f);
        Material white = GetMaterial("Lineas", Color.white, 0.3f);
        Material ballMat = GetMaterial("Balon", Color.white, 0.5f, GetBallTexture());

        Light sun = Object.FindFirstObjectByType<Light>();
        if (sun != null)
        {
            sun.name = "Sol";
            sun.shadows = LightShadows.Soft;
            sun.transform.rotation = Quaternion.Euler(50f, -30f, 0f);
        }

        BuildPitch(grass, white);
        BuildGoal(+1, white);
        BuildGoal(-1, white);

        BallPhysics ball = BuildBall(ballMat);
        GameObject selected;

        if (dribble)
        {
            // Demo de conducción: jugador virtual en el centro del campo
            var demo = new GameObject("DemoConduccion");
            demo.transform.position = Vector3.zero;
            demo.AddComponent<DribbleDemo>().ball = ball;
            ball.transform.position = new Vector3(0f, ball.radius, 1f);
            selected = demo;
        }
        else
        {
            // Banco de pruebas en posición de tiro libre: 25 m frente a la portería norte
            var tester = new GameObject("BancoDePruebas");
            tester.transform.position = new Vector3(0f, 0f, FieldLength / 2f - 25f);
            tester.AddComponent<BallKickTester>().ball = ball;
            ball.transform.position = tester.transform.position + Vector3.up * ball.radius;
            selected = tester;
        }

        Camera cam = Camera.main;
        if (cam != null)
        {
            cam.nearClipPlane = 0.05f;
            cam.fieldOfView = 50f;
            var follow = cam.gameObject.AddComponent<BallCamera>();
            follow.target = ball.transform;
            if (dribble) follow.offset = new Vector3(0f, 7f, -9f);
            cam.transform.position = ball.transform.position + follow.offset;
            cam.transform.LookAt(ball.transform);
        }

        Selection.activeGameObject = selected;
        string path = $"{Root}/Scenes/{sceneName}.unity";
        EditorSceneManager.SaveScene(scene, path);
        Debug.Log($"Fútbol: escena creada en {path}. Dale Play.");
    }

    // ───────────────────────────── Cancha ─────────────────────────────

    static void BuildPitch(Material grass, Material white)
    {
        var pitch = new GameObject("Cancha");

        var ground = GameObject.CreatePrimitive(PrimitiveType.Cube);
        ground.name = "Cesped";
        ground.layer = LayerMask.NameToLayer("Ground");
        ground.transform.SetParent(pitch.transform);
        ground.transform.position = new Vector3(0f, -0.1f, 0f);       // superficie en y = 0
        ground.transform.localScale = new Vector3(FieldWidth + 10f, 0.2f, FieldLength + 10f);
        ground.GetComponent<Renderer>().sharedMaterial = grass;
        ground.isStatic = true;

        Transform lines = new GameObject("Lineas").transform;
        lines.SetParent(pitch.transform);

        float hx = FieldWidth / 2f, hz = FieldLength / 2f;
        Line(lines, white, new Vector3(-hx, 0, -hz), new Vector3(-hx, 0, hz));   // bandas
        Line(lines, white, new Vector3(hx, 0, -hz), new Vector3(hx, 0, hz));
        Line(lines, white, new Vector3(-hx, 0, -hz), new Vector3(hx, 0, -hz));   // líneas de meta
        Line(lines, white, new Vector3(-hx, 0, hz), new Vector3(hx, 0, hz));
        Line(lines, white, new Vector3(-hx, 0, 0), new Vector3(hx, 0, 0));       // medio campo
        Arc(lines, white, Vector3.zero, CircleRadius, 0f, 360f, 64);
        Spot(lines, white, Vector3.zero);

        foreach (int s in new[] { -1, 1 })
        {
            float gl = s * hz;

            float pa = PenaltyAreaWidth / 2f, pz = gl - s * PenaltyAreaDepth;
            Line(lines, white, new Vector3(-pa, 0, pz), new Vector3(pa, 0, pz));
            Line(lines, white, new Vector3(-pa, 0, gl), new Vector3(-pa, 0, pz));
            Line(lines, white, new Vector3(pa, 0, gl), new Vector3(pa, 0, pz));

            float ga = GoalAreaWidth / 2f, gz = gl - s * GoalAreaDepth;
            Line(lines, white, new Vector3(-ga, 0, gz), new Vector3(ga, 0, gz));
            Line(lines, white, new Vector3(-ga, 0, gl), new Vector3(-ga, 0, gz));
            Line(lines, white, new Vector3(ga, 0, gl), new Vector3(ga, 0, gz));

            // Punto penal y semicírculo (solo la parte fuera del área)
            Vector3 spot = new Vector3(0f, 0f, gl - s * PenaltySpotDistance);
            Spot(lines, white, spot);
            float half = Mathf.Acos((PenaltyAreaDepth - PenaltySpotDistance) / CircleRadius) * Mathf.Rad2Deg;
            float toCenter = s > 0 ? 180f : 0f;
            Arc(lines, white, spot, CircleRadius, toCenter - half, toCenter + half, 24);

            // Arcos de esquina
            foreach (int sx in new[] { -1, 1 })
            {
                float aZ = s > 0 ? 180f : 0f, aX = sx > 0 ? 270f : 90f;
                float a0 = Mathf.Min(aZ, aX), a1 = Mathf.Max(aZ, aX);
                if (a1 - a0 > 180f) { float t = a0 + 360f; a0 = a1; a1 = t; }
                Arc(lines, white, new Vector3(sx * hx, 0, gl), CornerRadius, a0, a1, 8);
            }
        }
    }

    static void Line(Transform parent, Material m, Vector3 a, Vector3 b)
    {
        var go = GameObject.CreatePrimitive(PrimitiveType.Cube);
        Object.DestroyImmediate(go.GetComponent<Collider>());
        go.name = "Linea";
        go.transform.SetParent(parent);
        Vector3 d = b - a;
        go.transform.position = (a + b) * 0.5f + Vector3.up * 0.005f;
        go.transform.rotation = Quaternion.LookRotation(d.normalized, Vector3.up);
        go.transform.localScale = new Vector3(LineWidth, 0.01f, d.magnitude + LineWidth);
        var r = go.GetComponent<Renderer>();
        r.sharedMaterial = m;
        r.shadowCastingMode = ShadowCastingMode.Off;
        go.isStatic = true;
    }

    /// <summary>Arco con ángulos en grados medidos desde +Z hacia +X.</summary>
    static void Arc(Transform parent, Material m, Vector3 center, float radius, float fromDeg, float toDeg, int segments)
    {
        Vector3 Point(float deg)
        {
            float rad = deg * Mathf.Deg2Rad;
            return center + new Vector3(Mathf.Sin(rad), 0f, Mathf.Cos(rad)) * radius;
        }
        for (int i = 0; i < segments; i++)
        {
            float a = Mathf.Lerp(fromDeg, toDeg, (float)i / segments);
            float b = Mathf.Lerp(fromDeg, toDeg, (float)(i + 1) / segments);
            Line(parent, m, Point(a), Point(b));
        }
    }

    static void Spot(Transform parent, Material m, Vector3 pos)
    {
        var go = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
        Object.DestroyImmediate(go.GetComponent<Collider>());
        go.name = "Punto";
        go.transform.SetParent(parent);
        go.transform.position = pos + Vector3.up * 0.005f;
        go.transform.localScale = new Vector3(0.22f, 0.005f, 0.22f);
        go.GetComponent<Renderer>().sharedMaterial = m;
        go.isStatic = true;
    }

    // ───────────────────────────── Porterías ─────────────────────────────

    static void BuildGoal(int s, Material white)
    {
        int layer = LayerMask.NameToLayer("Goal");
        float z = s * FieldLength / 2f;

        var goal = new GameObject(s > 0 ? "Porteria_Norte" : "Porteria_Sur") { layer = layer };
        var frame = goal.AddComponent<BallSurface>();   // material compartido por postes y travesaño
        frame.restitution = 0.65f;
        frame.friction = 0.3f;

        float px = GoalWidth / 2f + PostDiameter / 2f;   // eje de cada poste
        float frameHeight = GoalHeight + PostDiameter;

        foreach (int sx in new[] { -1, 1 })
        {
            var post = Cylinder("Poste", goal.transform, white, layer);
            post.transform.position = new Vector3(sx * px, frameHeight / 2f, z);
            post.transform.localScale = new Vector3(PostDiameter, frameHeight / 2f, PostDiameter);
        }

        var bar = Cylinder("Travesano", goal.transform, white, layer);
        bar.transform.position = new Vector3(0f, GoalHeight + PostDiameter / 2f, z);
        bar.transform.rotation = Quaternion.Euler(0f, 0f, 90f);
        bar.transform.localScale = new Vector3(PostDiameter, px + PostDiameter / 2f, PostDiameter);

        // Red: colliders invisibles que absorben casi toda la energía (luego se puede cambiar por Cloth)
        float outer = 2f * px + PostDiameter;
        Net(goal.transform, layer, "Red_Fondo", new Vector3(0f, frameHeight / 2f, z + s * NetDepth), new Vector3(outer, frameHeight, 0.05f));
        Net(goal.transform, layer, "Red_Techo", new Vector3(0f, frameHeight, z + s * NetDepth / 2f), new Vector3(outer, 0.05f, NetDepth));
        foreach (int sx in new[] { -1, 1 })
            Net(goal.transform, layer, "Red_Lateral", new Vector3(sx * px, frameHeight / 2f, z + s * NetDepth / 2f), new Vector3(0.05f, frameHeight, NetDepth));
    }

    static GameObject Cylinder(string name, Transform parent, Material m, int layer)
    {
        var go = GameObject.CreatePrimitive(PrimitiveType.Cylinder);   // trae CapsuleCollider, sirve para postes
        go.name = name;
        go.layer = layer;
        go.transform.SetParent(parent);
        go.GetComponent<Renderer>().sharedMaterial = m;
        go.isStatic = true;
        return go;
    }

    static void Net(Transform parent, int layer, string name, Vector3 center, Vector3 size)
    {
        var go = new GameObject(name) { layer = layer };
        go.transform.SetParent(parent);
        go.transform.position = center;
        go.AddComponent<BoxCollider>().size = size;
        var surface = go.AddComponent<BallSurface>();
        surface.restitution = 0.05f;
        surface.friction = 0.9f;
        go.isStatic = true;
    }

    // ───────────────────────────── Balón ─────────────────────────────

    static BallPhysics BuildBall(Material m)
    {
        var go = new GameObject("Balon") { layer = LayerMask.NameToLayer("Ball") };
        go.AddComponent<SphereCollider>();
        var rb = go.AddComponent<Rigidbody>();
        rb.isKinematic = true;
        rb.interpolation = RigidbodyInterpolation.Interpolate;
        var ball = go.AddComponent<BallPhysics>();
        ball.obstacleMask = LayerMask.GetMask("Goal", "Player");
        go.GetComponent<SphereCollider>().radius = ball.radius;

        // El objeto raíz debe tener escala 1; el tamaño visual va en un hijo
        var visual = GameObject.CreatePrimitive(PrimitiveType.Sphere);
        Object.DestroyImmediate(visual.GetComponent<Collider>());
        visual.name = "Visual";
        visual.layer = go.layer;
        visual.transform.SetParent(go.transform, false);
        visual.transform.localScale = Vector3.one * (ball.radius * 2f);
        visual.GetComponent<Renderer>().sharedMaterial = m;
        return ball;
    }

    // ───────────────────────────── Materiales ─────────────────────────────

    static Material GetMaterial(string name, Color color, float smoothness, Texture2D texture = null)
    {
        string path = $"{Root}/Materials/{name}.mat";
        var mat = AssetDatabase.LoadAssetAtPath<Material>(path);
        if (mat == null)
        {
            Shader shader = Shader.Find("Universal Render Pipeline/Lit");
            if (shader == null) shader = Shader.Find("Standard");
            mat = new Material(shader);
            AssetDatabase.CreateAsset(mat, path);
        }
        if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", color);
        if (mat.HasProperty("_Color")) mat.SetColor("_Color", color);
        if (mat.HasProperty("_Smoothness")) mat.SetFloat("_Smoothness", smoothness);
        if (mat.HasProperty("_Glossiness")) mat.SetFloat("_Glossiness", smoothness);
        if (texture != null)
        {
            if (mat.HasProperty("_BaseMap")) mat.SetTexture("_BaseMap", texture);
            if (mat.HasProperty("_MainTex")) mat.SetTexture("_MainTex", texture);
        }
        EditorUtility.SetDirty(mat);
        return mat;
    }

    /// <summary>Textura de paneles en damero: hace visible el giro del balón.</summary>
    static Texture2D GetBallTexture()
    {
        string path = $"{Root}/Textures/BalonPaneles.png";
        if (!File.Exists(path))
        {
            var tex = new Texture2D(512, 256, TextureFormat.RGBA32, false);
            var dark = new Color(0.08f, 0.08f, 0.1f);
            for (int y = 0; y < 256; y++)
                for (int x = 0; x < 512; x++)
                    tex.SetPixel(x, y, (((x / 64) + (y / 64)) & 1) == 0 ? dark : Color.white);
            File.WriteAllBytes(path, tex.EncodeToPNG());
            Object.DestroyImmediate(tex);
            AssetDatabase.ImportAsset(path);
        }
        return AssetDatabase.LoadAssetAtPath<Texture2D>(path);
    }
}
