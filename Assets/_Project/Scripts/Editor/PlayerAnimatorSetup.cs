using UnityEditor;
using UnityEditor.Animations;
using UnityEditor.SceneManagement;
using UnityEngine;

/// <summary>
/// Fútbol > 5. Actualizar jugador
/// Pone en el personaje de la escena el PlayerMotor y los controladores de conducción y tiro (así se ven en el
/// Inspector sin dar Play) y crea su Animator: parado, locomoción con cadencia variable y frenada.
/// Se puede ejecutar varias veces.
/// </summary>
public static class PlayerAnimatorSetup
{
    const string Folder = "Assets/_Project/Animations/";
    const string ControllerPath = Folder + "Jugador.controller";
    public const string StopClipPath = Folder + "run_to_stop_anim.fbx";

    [MenuItem("Fútbol/5. Actualizar jugador", priority = 5)]
    static void UpdatePlayer()
    {
        if (EditorApplication.isPlayingOrWillChangePlaymode) { Debug.LogError("Fútbol: detén el juego antes de actualizar el jugador."); return; }
        var demo = Object.FindFirstObjectByType<DribbleDemo>();
        if (demo == null || demo.character == null)
        {
            Debug.LogError("Fútbol: abre la escena PruebaConduccion (con su personaje configurado) y vuelve a ejecutarlo.");
            return;
        }
        AnimationClip idle = LoadClip(Folder + "idle_anim.fbx"), jog = LoadClip(Folder + "jog_anim.fbx"), run = LoadClip(Folder + "running_anim.fbx");
        if (idle == null || jog == null || run == null) { Debug.LogError("Fútbol: faltan idle_anim, jog_anim o running_anim en " + Folder); return; }

        Animator character = demo.character;
        AnimatorController controller = BuildController(idle, jog, run);
        Undo.RecordObject(character, "Actualizar jugador");
        character.runtimeAnimatorController = controller;
        PrefabUtility.RecordPrefabInstancePropertyModifications(character);
        AddComponents(character, demo.ball);
        Selection.activeGameObject = character.gameObject;
        EditorSceneManager.MarkSceneDirty(character.gameObject.scene);
        Debug.Log("Fútbol: jugador actualizado con PlayerMotor y animación nueva. Guarda la escena con Ctrl+S.");
    }

    public static void AddComponents(Animator character, BallPhysics ball)
    {
        TuningAssetSetup.EnsureAssets();
        GameObject go = character.gameObject;
        var motor = Ensure<PlayerMotor>(go);
        if (motor.config == null) motor.config = Resources.Load<PlayerMovementConfig>(TuningAsset.ResourcesFolder + "/" + PlayerMovementConfig.AssetName);
        var dribble = Ensure<DribbleController>(go);
        if (dribble.config == null) dribble.config = Resources.Load<DribbleConfig>(TuningAsset.ResourcesFolder + "/" + DribbleConfig.AssetName);
        dribble.ball = ball; dribble.motor = motor;
        var shot = Ensure<ShotController>(go);
        if (shot.config == null) shot.config = Resources.Load<ShotConfig>(TuningAsset.ResourcesFolder + "/" + ShotConfig.AssetName);
        shot.ball = ball; shot.motor = motor; shot.dribble = dribble;
        Ensure<FixedStepInterpolator>(go);
        EditorUtility.SetDirty(motor); EditorUtility.SetDirty(dribble); EditorUtility.SetDirty(shot);
    }

    static T Ensure<T>(GameObject go) where T : Component
    {
        T existing = go.GetComponent<T>();
        return existing != null ? existing : Undo.AddComponent<T>(go);
    }

    public static AnimatorController BuildController(AnimationClip idle, AnimationClip jog, AnimationClip run)
    {
        AnimationClip stop = PrepareStopClip();

        if (AssetDatabase.LoadAssetAtPath<AnimatorController>(ControllerPath) != null) AssetDatabase.DeleteAsset(ControllerPath);
        AnimatorController controller = AnimatorController.CreateAnimatorControllerAtPath(ControllerPath);
        controller.AddParameter(PlayerMotor.RunBlendParameter, AnimatorControllerParameterType.Float);
        controller.AddParameter(PlayerMotor.MotionRateParameter, AnimatorControllerParameterType.Float);
        controller.AddParameter(PlayerMotor.MovingParameter, AnimatorControllerParameterType.Bool);
        controller.AddParameter(PlayerMotor.BrakingParameter, AnimatorControllerParameterType.Bool);

        AnimatorStateMachine machine = controller.layers[0].stateMachine;

        // Parado va en su propio estado: mezclado con el trote, sus 10 s de duración alargaban el ciclo
        // y casi congelaban las piernas al arrancar y al frenar
        AnimatorState idleState = machine.AddState("Parado");
        idleState.motion = idle;
        machine.defaultState = idleState;

        AnimatorState move = controller.CreateBlendTreeInController("Locomocion", out BlendTree tree, 0);
        tree.blendType = BlendTreeType.Simple1D;
        tree.blendParameter = PlayerMotor.RunBlendParameter;
        tree.useAutomaticThresholds = false;
        tree.AddChild(jog, 0f);
        tree.AddChild(run, 1f);
        move.speedParameterActive = true;
        move.speedParameter = PlayerMotor.MotionRateParameter;

        Link(idleState, move, 0.08f, 0f, (PlayerMotor.MovingParameter, true));

        if (stop != null)
        {
            AnimatorState brake = machine.AddState("Frenada");
            brake.motion = stop;
            brake.speed = 1.4f;
            Link(move, brake, 0.08f, 0.12f, (PlayerMotor.BrakingParameter, true));
            Link(brake, move, 0.08f, 0f, (PlayerMotor.MovingParameter, true), (PlayerMotor.BrakingParameter, false));
            AnimatorStateTransition settle = Link(brake, idleState, 0.2f, 0f, (PlayerMotor.MovingParameter, false));
            settle.hasExitTime = true;
            settle.exitTime = 0.7f;
        }
        Link(move, idleState, 0.15f, 0f, (PlayerMotor.MovingParameter, false));

        // IK Pass: los controladores mueven los pies y el cuerpo
        AnimatorControllerLayer[] layers = controller.layers;
        layers[0].iKPass = true;
        controller.layers = layers;
        EditorUtility.SetDirty(controller);
        AssetDatabase.SaveAssets();
        return controller;
    }

    static AnimatorStateTransition Link(AnimatorState from, AnimatorState to, float seconds, float offset, params (string name, bool value)[] conditions)
    {
        AnimatorStateTransition t = from.AddTransition(to);
        t.hasExitTime = false;
        t.hasFixedDuration = true;
        t.duration = seconds;
        t.offset = offset;
        t.interruptionSource = TransitionInterruptionSource.Destination;   // una orden nueva corta la transición
        foreach (var c in conditions) t.AddCondition(c.value ? AnimatorConditionMode.If : AnimatorConditionMode.IfNot, 0f, c.name);
        return t;
    }

    /// <summary>La frenada se reproduce una vez: sin bucle y sin forzar que el final coincida con el principio.</summary>
    static AnimationClip PrepareStopClip()
    {
        if (!(AssetImporter.GetAtPath(StopClipPath) is ModelImporter importer)) return null;
        ModelImporterClipAnimation[] clips = importer.clipAnimations;
        if (clips == null || clips.Length == 0) clips = importer.defaultClipAnimations;
        bool changed = false;
        foreach (ModelImporterClipAnimation c in clips)
            if (c.loopTime || c.loopPose) { c.loopTime = false; c.loopPose = false; changed = true; }
        if (changed) { importer.clipAnimations = clips; importer.SaveAndReimport(); }
        return LoadClip(StopClipPath);
    }

    static AnimationClip LoadClip(string path)
    {
        foreach (Object o in AssetDatabase.LoadAllAssetsAtPath(path))
            if (o is AnimationClip clip && !clip.name.StartsWith("__preview__")) return clip;
        return null;
    }
}
