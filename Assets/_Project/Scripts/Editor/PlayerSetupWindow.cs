using UnityEditor;
using UnityEditor.Animations;
using UnityEditor.SceneManagement;
using UnityEngine;

/// <summary>
/// Fútbol > 4. Configurar jugador animado
/// Prepara un personaje Humanoid (p. ej. de Mixamo) para interactuar físicamente con el balón:
///  - configura los clips (bucle, raíz fija) y crea un Animator Controller con un blend tree parado/trote/carrera;
///  - ajusta el Animator (sin root motion, Update Mode = Fixed);
///  - crea colliders de contacto con BallSurface en pies, espinillas, muslos, cadera, pecho y cabeza;
///  - si la escena tiene una DribbleDemo, le asigna el personaje.
/// </summary>
public class PlayerSetupWindow : EditorWindow
{
    public const string ContactPrefix = "Contacto_";

    Animator character;
    AnimationClip idle, jog, run;

    [MenuItem("Fútbol/4. Configurar jugador animado", priority = 4)]
    static void Open() => GetWindow<PlayerSetupWindow>("Jugador animado");

    void OnGUI()
    {
        EditorGUILayout.HelpBox(
            "1. Abre la escena de conducción y arrastra tu personaje a la jerarquía.\n" +
            "2. En el FBX del personaje, Rig = Humanoid.\n" +
            "3. Asigna aquí el personaje y los tres clips, y pulsa Configurar.",
            MessageType.Info);

        character = (Animator)EditorGUILayout.ObjectField("Personaje (en la escena)", character, typeof(Animator), true);
        idle = (AnimationClip)EditorGUILayout.ObjectField("Parado (idle)", idle, typeof(AnimationClip), false);
        jog = (AnimationClip)EditorGUILayout.ObjectField("Trote (jog)", jog, typeof(AnimationClip), false);
        run = (AnimationClip)EditorGUILayout.ObjectField("Carrera (run)", run, typeof(AnimationClip), false);

        string problem = Validate();
        if (problem != null) EditorGUILayout.HelpBox(problem, MessageType.Warning);

        EditorGUILayout.Space();
        using (new EditorGUI.DisabledScope(problem != null))
        {
            if (GUILayout.Button("Configurar jugador", GUILayout.Height(32))) Configure();
        }
        using (new EditorGUI.DisabledScope(character == null || EditorUtility.IsPersistent(character)))
        {
            if (GUILayout.Button("Solo regenerar colliders de contacto")) AddContacts(character);
            if (GUILayout.Button("Quitar colliders de contacto")) RemoveContacts(character);
        }
    }

    string Validate()
    {
        if (character == null) return "Falta el personaje.";
        if (EditorUtility.IsPersistent(character)) return "Arrastra el personaje desde la jerarquía de la escena, no desde la carpeta del proyecto.";
        if (!character.isHuman) return "El personaje no es Humanoid: en su FBX, pestaña Rig, pon Animation Type = Humanoid y pulsa Apply.";
        if (idle == null || jog == null || run == null) return "Faltan clips de animación.";
        return null;
    }

    void Configure()
    {
        idle = PrepareClip(idle);
        jog = PrepareClip(jog);
        run = PrepareClip(run);

        character.runtimeAnimatorController = CreateController(idle, jog, run);
        character.applyRootMotion = false;                          // el movimiento lo pone el código (clips "In Place")
        character.updateMode = AnimatorUpdateMode.Fixed;            // huesos al ritmo de la física
        character.cullingMode = AnimatorCullingMode.AlwaysAnimate;  // que los pies sigan tocando aunque no se vean
        EditorUtility.SetDirty(character);

        AddContacts(character);

        var demo = Object.FindFirstObjectByType<DribbleDemo>();
        if (demo != null)
        {
            demo.character = character;
            demo.autoDribble = false;   // solo contactos reales del cuerpo
            Vector3 p = demo.transform.position;
            character.transform.position = new Vector3(p.x, demo.ball != null ? demo.ball.groundHeight : 0f, p.z);
            EditorUtility.SetDirty(demo);
        }

        EditorSceneManager.MarkSceneDirty(character.gameObject.scene);
        Debug.Log("Fútbol: jugador configurado." + (demo != null ? " Asignado a la DribbleDemo de la escena." : " No hay DribbleDemo en esta escena."));
    }

    // ───────────────────────────── Animaciones ─────────────────────────────

    static AnimationClip PrepareClip(AnimationClip clip)
    {
        string path = AssetDatabase.GetAssetPath(clip);
        if (!(AssetImporter.GetAtPath(path) is ModelImporter importer)) return clip;   // clip suelto (.anim)

        if (importer.animationType != ModelImporterAnimationType.Human)
            Debug.LogWarning($"Fútbol: {path} no usa Rig Humanoid. Ponlo en Humanoid con 'Copy From Other Avatar' (el de tu personaje).");

        ModelImporterClipAnimation[] clips = importer.clipAnimations;
        if (clips == null || clips.Length == 0) clips = importer.defaultClipAnimations;
        foreach (ModelImporterClipAnimation c in clips)
        {
            c.loopTime = true;
            c.loopPose = true;
            c.lockRootRotation = true;          // Root Transform Rotation: Bake Into Pose
            c.lockRootHeightY = true;           // Root Transform Position (Y): Bake Into Pose
            // Root Transform Position (XZ) SIN "Bake Into Pose": Unity extrae el avance del clip como root motion
            // y, como el Animator no aplica root motion, el cuerpo se queda en su sitio. Así funcionan tanto los
            // clips "In Place" como los que avanzan (p. ej. un dribble sin opción In Place).
            c.lockRootPositionXZ = false;
            c.keepOriginalOrientation = true;
            c.keepOriginalPositionY = true;
            c.keepOriginalPositionXZ = true;
        }
        importer.clipAnimations = clips;
        importer.SaveAndReimport();

        foreach (Object o in AssetDatabase.LoadAllAssetsAtPath(path))
            if (o is AnimationClip ac && !ac.name.StartsWith("__preview__") && ac.name == clip.name) return ac;
        foreach (Object o in AssetDatabase.LoadAllAssetsAtPath(path))
            if (o is AnimationClip ac && !ac.name.StartsWith("__preview__")) return ac;
        return clip;
    }

    static AnimatorController CreateController(AnimationClip idle, AnimationClip jog, AnimationClip run)
    {
        const string dir = "Assets/_Project/Animations";
        if (!AssetDatabase.IsValidFolder(dir)) AssetDatabase.CreateFolder("Assets/_Project", "Animations");
        string path = AssetDatabase.GenerateUniqueAssetPath(dir + "/JugadorLocomocion.controller");

        AnimatorController controller = AnimatorController.CreateAnimatorControllerAtPath(path);
        controller.AddParameter(DribbleDemo.GaitParameter, AnimatorControllerParameterType.Float);

        controller.CreateBlendTreeInController("Locomocion", out BlendTree tree, 0);
        tree.blendType = BlendTreeType.Simple1D;
        tree.blendParameter = DribbleDemo.GaitParameter;
        tree.useAutomaticThresholds = false;
        tree.AddChild(idle, 0f);   // Gait 0 = parado
        tree.AddChild(jog, 1f);    // Gait 1 = trote
        tree.AddChild(run, 2f);    // Gait 2 = carrera

        // IK Pass: necesario para que el DribbleController pueda mover los pies hacia el balón
        AnimatorControllerLayer[] layers = controller.layers;
        layers[0].iKPass = true;
        controller.layers = layers;

        AssetDatabase.SaveAssets();
        return controller;
    }

    // ───────────────────────────── Colliders de contacto ─────────────────────────────
    // Valores de restitución, fricción y masa efectiva aproximados: ajústalos en cada BallSurface.

    public static void AddContacts(Animator a)
    {
        RemoveContacts(a);
        int layer = LayerMask.NameToLayer("Player");
        if (layer < 0) { Debug.LogError("Fútbol: falta la capa 'Player'. Ejecuta Fútbol > 1. Configurar proyecto."); return; }
        float ground = a.transform.position.y;

        Foot(a, HumanBodyBones.RightFoot, HumanBodyBones.RightToes, "Pie derecho", ground, layer);
        Foot(a, HumanBodyBones.LeftFoot, HumanBodyBones.LeftToes, "Pie izquierdo", ground, layer);
        // Espinilla: termina ~9 cm sobre el tobillo (esa zona la cubren el botín y el empeine) y con grosor real.
        // Si llegara hasta el tobillo, en golpes a ras de suelo (picado) tocaría el balón antes que el pie.
        Limb(a, HumanBodyBones.RightLowerLeg, HumanBodyBones.RightFoot, "Espinilla derecha", 0.045f, layer, 0.50f, 0.5f, 3f, 0.09f);
        Limb(a, HumanBodyBones.LeftLowerLeg, HumanBodyBones.LeftFoot, "Espinilla izquierda", 0.045f, layer, 0.50f, 0.5f, 3f, 0.09f);
        Limb(a, HumanBodyBones.RightUpperLeg, HumanBodyBones.RightLowerLeg, "Muslo derecho", 0.08f, layer, 0.35f, 0.5f, 7f);
        Limb(a, HumanBodyBones.LeftUpperLeg, HumanBodyBones.LeftLowerLeg, "Muslo izquierdo", 0.08f, layer, 0.35f, 0.5f, 7f);
        Sphere(a, HumanBodyBones.Hips, "Cadera", 0.15f, Vector3.zero, layer, 0.30f, 0.5f, 15f);
        Transform chest = a.GetBoneTransform(HumanBodyBones.Chest);
        Sphere(a, chest != null ? HumanBodyBones.Chest : HumanBodyBones.Spine, "Pecho", 0.16f, Vector3.up * 0.05f, layer, 0.25f, 0.6f, 20f);
        Sphere(a, HumanBodyBones.Head, "Cabeza", 0.11f, Vector3.up * 0.08f, layer, 0.60f, 0.4f, 5f);

        EditorUtility.SetDirty(a.gameObject);
        if (!EditorUtility.IsPersistent(a)) EditorSceneManager.MarkSceneDirty(a.gameObject.scene);
    }

    public static void RemoveContacts(Animator a)
    {
        // Si el Inspector está mostrando un collider que vamos a borrar, Unity lanza errores de
        // "SerializedObjectNotCreatableException": seleccionamos el personaje antes de borrar.
        Selection.activeGameObject = a.gameObject;

        foreach (Transform t in a.GetComponentsInChildren<Transform>(true))
            if (t != null && t.name.StartsWith(ContactPrefix)) Object.DestroyImmediate(t.gameObject);
    }

    static void Foot(Animator a, HumanBodyBones footBone, HumanBodyBones toesBone, string name, float ground, int layer)
    {
        Transform foot = a.GetBoneTransform(footBone);
        if (foot == null) return;
        Transform toes = a.GetBoneTransform(toesBone);

        Vector3 forward = toes != null ? toes.position - foot.position : a.transform.forward * 0.14f;
        forward = Vector3.ProjectOnPlane(forward, Vector3.up);
        if (forward.sqrMagnitude < 1e-6f) forward = a.transform.forward * 0.14f;
        float toeLength = forward.magnitude;
        float ankle = Mathf.Max(0.05f, foot.position.y - ground);

        GameObject go = Create(foot, name, foot.position, Quaternion.LookRotation(forward.normalized, Vector3.up), layer);
        float s = WorldScale(go);
        // Botín como cápsula a lo largo del pie (del talón a la punta), apoyada en el suelo: empeine y bordes
        // redondeados, punta redondeada. Así los golpes con el borde o la punta salen como en la realidad.
        float zMin = -0.06f, zMax = toeLength + 0.08f;
        float radius = Mathf.Clamp(ankle * 0.55f, 0.035f, 0.05f);
        var capsule = go.AddComponent<CapsuleCollider>();
        capsule.direction = 2;   // eje Z = hacia la punta
        capsule.radius = radius / s;
        capsule.height = (zMax - zMin) / s;
        capsule.center = new Vector3(0f, -ankle + radius, (zMin + zMax) * 0.5f) / s;
        Surface(go, 0.50f, 0.55f, 2f);

        // Empeine: superficie casi plana sobre los cordones, inclinada ~25° hacia la punta (como el dorso del pie).
        // Es la que permite golpear un poco por debajo del centro sin poner el pie vertical, y elevar el balón.
        const float slope = 25f, thickness = 0.02f;
        Vector3 normal = Quaternion.AngleAxis(slope, Vector3.right) * Vector3.up;      // marco del pie
        Vector3 top = new Vector3(0f, -ankle + 2f * radius + 0.004f, 0.075f);           // centro de la cara superior
        var plate = new GameObject(ContactPrefix + name.Replace("Pie", "Empeine")) { layer = layer };
        plate.transform.SetParent(go.transform, false);
        plate.transform.localPosition = (top - normal * thickness * 0.5f) / s;
        plate.transform.localRotation = Quaternion.AngleAxis(slope, Vector3.right);
        plate.AddComponent<BoxCollider>().size = new Vector3(0.07f, thickness, 0.09f) / s;
        Surface(plate, 0.50f, 0.55f, 2f);
    }

    static void Limb(Animator a, HumanBodyBones fromBone, HumanBodyBones toBone, string name, float radius,
                     int layer, float e, float mu, float mass, float trimEnd = 0f)
    {
        Transform from = a.GetBoneTransform(fromBone), to = a.GetBoneTransform(toBone);
        if (from == null || to == null) return;
        Vector3 d = to.position - from.position;
        float full = d.magnitude;
        if (full < 1e-4f) return;
        Vector3 dir = d / full;
        Vector3 end = to.position - dir * Mathf.Min(trimEnd, full * 0.5f);   // recorta el extremo final
        float length = Vector3.Distance(from.position, end);

        GameObject go = Create(from, name, (from.position + end) * 0.5f, Quaternion.FromToRotation(Vector3.up, dir), layer);
        float s = WorldScale(go);
        var capsule = go.AddComponent<CapsuleCollider>();
        capsule.direction = 1;
        capsule.radius = radius / s;
        capsule.height = Mathf.Max(length, radius * 2f) / s;
        Surface(go, e, mu, mass);
    }

    static void Sphere(Animator a, HumanBodyBones bone, string name, float radius, Vector3 worldOffset,
                       int layer, float e, float mu, float mass)
    {
        Transform t = a.GetBoneTransform(bone);
        if (t == null) return;
        GameObject go = Create(t, name, t.position + worldOffset, Quaternion.identity, layer);
        var sphere = go.AddComponent<SphereCollider>();
        sphere.radius = radius / WorldScale(go);
        Surface(go, e, mu, mass);
    }

    static GameObject Create(Transform parent, string name, Vector3 position, Quaternion rotation, int layer)
    {
        var go = new GameObject(ContactPrefix + name) { layer = layer };
        go.transform.SetParent(parent, false);
        go.transform.SetPositionAndRotation(position, rotation);
        return go;
    }

    static float WorldScale(GameObject go)
    {
        Vector3 s = go.transform.lossyScale;
        float v = (Mathf.Abs(s.x) + Mathf.Abs(s.y) + Mathf.Abs(s.z)) / 3f;
        return v > 1e-6f ? v : 1f;
    }

    static void Surface(GameObject go, float e, float mu, float mass)
    {
        var surface = go.AddComponent<BallSurface>();
        surface.restitution = e;
        surface.friction = mu;
        surface.effectiveMass = mass;
        surface.trackMotion = true;
    }
}
