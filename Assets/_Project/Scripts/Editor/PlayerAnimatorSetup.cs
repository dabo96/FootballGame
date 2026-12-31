using UnityEditor;
using UnityEditor.Animations;
using UnityEditor.SceneManagement;
using UnityEngine;

/// <summary>
/// Fútbol > 5. Actualizar jugador
/// Pone en el personaje de la escena el PlayerMotor y los controladores de conducción y tiro (así se ven en el
/// Inspector sin dar Play) y crea su Animator: parado, locomoción con cadencia variable, frenada y pases parado.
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
        if (dribble.passConfig == null) dribble.passConfig = Resources.Load<PassConfig>(TuningAsset.ResourcesFolder + "/" + PassConfig.AssetName);
        var pass = Ensure<PassController>(go);
        pass.motor = motor; pass.dribble = dribble;
        shot.ball = ball; shot.motor = motor; shot.dribble = dribble;
        Ensure<FixedStepInterpolator>(go);
        EditorUtility.SetDirty(motor); EditorUtility.SetDirty(dribble); EditorUtility.SetDirty(shot); EditorUtility.SetDirty(pass);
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

        controller.AddParameter(new AnimatorControllerParameter { name = PlayerMotor.KickRateParameter, type = AnimatorControllerParameterType.Float, defaultFloat = 1f });
        controller.AddParameter(PlayerMotor.ShuffleXParameter, AnimatorControllerParameterType.Float);
        controller.AddParameter(PlayerMotor.ShuffleZParameter, AnimatorControllerParameterType.Float);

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

        // Pases parado: los dispara el PlayerMotor por nombre; vuelven solos
        AnimationClip pass = PreparePassClip();
        AddKick(machine, idleState, move, PlayerMotor.KickRightState, pass, false);
        AddKick(machine, idleState, move, PlayerMotor.KickLeftState, pass, true);
        AnimationClip chip = PackClip("Chip.fbx"), strike = PackClip("strike foward jog.fbx");
        AddRunKick(machine, idleState, move, PlayerMotor.RunKickRightState, chip, false);
        AddRunKick(machine, idleState, move, PlayerMotor.RunKickLeftState, chip, true);
        AddRunKick(machine, idleState, move, PlayerMotor.ShotRightState, strike, false);
        AddRunKick(machine, idleState, move, PlayerMotor.ShotLeftState, strike, true);
        AddShuffle(controller, idleState, move);

        // IK Pass: los controladores mueven los pies y el cuerpo
        AnimatorControllerLayer[] layers = controller.layers;
        layers[0].iKPass = true;
        controller.layers = layers;
        EditorUtility.SetDirty(controller);
        AssetDatabase.SaveAssets();
        return controller;
    }

    /// <summary>Pase parado. El clip golpea con la derecha; para la izquierda se refleja.</summary>
    static void AddKick(AnimatorStateMachine machine, AnimatorState idle, AnimatorState move, string name, AnimationClip clip, bool mirror)
    {
        if (clip == null) return;
        AnimatorState state = machine.AddState(name);
        state.motion = clip;
        state.mirror = mirror;
        state.speedParameterActive = true;
        state.speedParameter = PlayerMotor.KickRateParameter;
        AnimatorStateTransition run = Link(state, move, 0.15f, 0f, (PlayerMotor.MovingParameter, true));
        run.hasExitTime = true;
        run.exitTime = 0.5f;   // no corta el golpe
        AnimatorStateTransition rest = Link(state, idle, 0.25f, 0f);
        rest.hasExitTime = true;
        rest.exitTime = 0.7f;
    }

    /// <summary>"Soccer Pass": lo convierte a Humanoid si hace falta y deja en la pose el pequeño paso que da el cuerpo,
    /// que es lo que mantiene clavado el pie de apoyo.</summary>
    static AnimationClip PreparePassClip()
    {
        const string path = Folder + "Soccer Pass.fbx";
        if (!(AssetImporter.GetAtPath(path) is ModelImporter importer))
        {
            Debug.LogWarning($"Fútbol: falta {path}. El pase parado se hará sin animación propia.");
            return null;
        }
        if (importer.animationType != ModelImporterAnimationType.Human && !AnimationPackSetup.ConvertToHumanoid(importer, path)) return null;
        ModelImporterClipAnimation[] clips = importer.clipAnimations;
        if (clips == null || clips.Length == 0) clips = importer.defaultClipAnimations;
        bool changed = false;
        foreach (ModelImporterClipAnimation c in clips)
        {
            if (c.lockRootPositionXZ && c.keepOriginalPositionXZ && !c.loopTime) continue;
            c.lockRootPositionXZ = c.keepOriginalPositionXZ = true;
            c.loopTime = c.loopPose = false;
            changed = true;
        }
        if (changed) { importer.clipAnimations = clips; importer.SaveAndReimport(); }
        return LoadClip(path);
    }

    /// <summary>Pase en carrera y tiro. Los clips golpean con la derecha; para la izquierda se reflejan.</summary>
    static void AddRunKick(AnimatorStateMachine machine, AnimatorState idle, AnimatorState move, string name, AnimationClip clip, bool mirror)
    {
        if (clip == null) return;
        AnimatorState state = machine.AddState(name);
        state.motion = clip;
        state.mirror = mirror;
        state.speedParameterActive = true;
        state.speedParameter = PlayerMotor.KickRateParameter;
        // Normalmente lo saca el PlayerMotor justo después del golpe; esto es solo por si acaso
        AnimatorStateTransition run = Link(state, move, 0.2f, 0f, (PlayerMotor.MovingParameter, true));
        run.hasExitTime = true;
        run.exitTime = 0.6f;
        AnimatorStateTransition rest = Link(state, idle, 0.2f, 0f, (PlayerMotor.MovingParameter, false));
        rest.hasExitTime = true;
        rest.exitTime = 0.45f;
    }

    /// <summary>Pasos cortos para recolocarse mirando al balón: adelante, atrás y a los lados.</summary>
    static void AddShuffle(AnimatorController controller, AnimatorState idle, AnimatorState move)
    {
        AnimationClip forward = LoadClip(Folder + "jog_anim.fbx"), back = PackClip("jog backward.fbx"),
                      left = PackClip("jog strafe left.fbx"), right = PackClip("jog strafe right.fbx");
        if (forward == null || back == null || left == null || right == null) return;
        controller.AddParameter(PlayerMotor.ShufflingParameter, AnimatorControllerParameterType.Bool);
        AnimatorState state = controller.CreateBlendTreeInController(PlayerMotor.ShuffleState, out BlendTree tree, 0);
        tree.blendType = BlendTreeType.SimpleDirectional2D;
        tree.blendParameter = PlayerMotor.ShuffleXParameter;
        tree.blendParameterY = PlayerMotor.ShuffleZParameter;
        tree.AddChild(forward, new Vector2(0f, 1f));
        tree.AddChild(back, new Vector2(0f, -1f));
        tree.AddChild(left, new Vector2(-1f, 0f));
        tree.AddChild(right, new Vector2(1f, 0f));
        state.speedParameterActive = true;
        state.speedParameter = PlayerMotor.MotionRateParameter;

        // El paso de ajuste tiene prioridad sobre correr: va primero en la lista de transiciones
        AddFirst(idle, state, 0.1f);
        AddFirst(move, state, 0.12f);
        Link(state, move, 0.12f, 0f, (PlayerMotor.ShufflingParameter, false), (PlayerMotor.MovingParameter, true));
        Link(state, idle, 0.15f, 0f, (PlayerMotor.ShufflingParameter, false), (PlayerMotor.MovingParameter, false));
    }

    static void AddFirst(AnimatorState from, AnimatorState to, float seconds)
    {
        AnimatorStateTransition added = Link(from, to, seconds, 0f, (PlayerMotor.ShufflingParameter, true));
        var ordered = new System.Collections.Generic.List<AnimatorStateTransition>(from.transitions);
        ordered.Remove(added);
        ordered.Insert(0, added);
        from.transitions = ordered.ToArray();
    }

    static AnimationClip PackClip(string file)
    {
        string path = Folder + file;
        if (AssetImporter.GetAtPath(path) is ModelImporter importer && importer.animationType != ModelImporterAnimationType.Human)
            AnimationPackSetup.ConvertToHumanoid(importer, path);   // recién descargado
        AnimationClip clip = LoadClip(path);
        if (clip != null && clip.isHumanMotion) return clip;
        Debug.LogWarning($"Fútbol: no puedo usar {Folder + file}. Ejecuta Fútbol > 6. Preparar pack de animaciones y repite este paso.");
        return null;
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
