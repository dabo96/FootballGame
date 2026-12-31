using UnityEngine;
using UnityEngine.InputSystem;

/// <summary>
/// Única puerta de entrada de los controles (teclado y mando). El resto del juego lee intenciones, no teclas.
///
///  Acción             Teclado           Mando (Xbox / PlayStation)
///  Mover              WASD / flechas    stick izquierdo (360°, analógico)
///  Sprint             Shift             RB / R1 o RT / R2
///  Tirar (mantener)   Espacio           X / □
///  Tipo de golpe      1–5               cruceta ← →
///  Pase raso          K                 A / ✕   (mantener = más fuerte)
///  Toque largo        J                 Y / △
///  Parar              L                 B / ○
///  Reiniciar balón    R                 Start / Options
///  Cámara lenta       M                 Select / Share
///  Cambiar cámara     V                 pulsar stick derecho
///  Pruebas            N compañero sí/no · I control con intención · T toques asistidos · C limpiar
/// </summary>
[DefaultExecutionOrder(-500)]   // leer antes que los scripts que consumen la entrada
public class MatchInput : MonoBehaviour
{
    /// <summary>Dirección de movimiento; magnitud 0–1 según cuánto se incline el stick.</summary>
    public Vector2 Move { get; private set; }
    public bool Sprint { get; private set; }
    public bool ShootPressed { get; private set; }
    public bool ShootReleased { get; private set; }
    public bool PassPressed { get; private set; }
    public bool PassReleased { get; private set; }
    public bool TeammatePressed { get; private set; }
    public bool LongTouchPressed { get; private set; }
    public bool StopPressed { get; private set; }
    public bool ResetPressed { get; private set; }
    public bool SlowMotionPressed { get; private set; }
    public bool CameraPressed { get; private set; }
    public bool ToggleControlPressed { get; private set; }
    public bool ToggleAssistPressed { get; private set; }
    public bool ClearPressed { get; private set; }
    /// <summary>Tipo de golpe elegido con las teclas 1–5 (0–4), o −1.</summary>
    public int ShotTypeKey { get; private set; } = -1;
    /// <summary>−1 / +1 al pulsar la cruceta: tipo de golpe anterior o siguiente.</summary>
    public int ShotTypeStep { get; private set; }

    // NonSerialized: si se recompila con el juego en marcha quedan en null y OnEnable las reconstruye
    [System.NonSerialized] InputActionMap map;
    [System.NonSerialized] InputAction move, sprint, shoot, pass, longTouch, stop, reset, slowMotion, camera, toggleControl, toggleAssist, clear, teammate, previousType, nextType;
    [System.NonSerialized] readonly InputAction[] typeKeys = new InputAction[5];

    void Build()
    {
        map = new InputActionMap("Partido");

        move = map.AddAction("Mover", InputActionType.Value);
        move.expectedControlType = "Vector2";
        move.AddCompositeBinding("2DVector").With("Up", "<Keyboard>/w").With("Down", "<Keyboard>/s")
                                            .With("Left", "<Keyboard>/a").With("Right", "<Keyboard>/d");
        move.AddCompositeBinding("2DVector").With("Up", "<Keyboard>/upArrow").With("Down", "<Keyboard>/downArrow")
                                            .With("Left", "<Keyboard>/leftArrow").With("Right", "<Keyboard>/rightArrow");
        move.AddBinding("<Gamepad>/leftStick");   // el stick ya trae zona muerta radial

        sprint = Button("Sprint", "<Keyboard>/leftShift", "<Gamepad>/rightShoulder", "<Gamepad>/rightTrigger");
        shoot = Button("Tirar", "<Keyboard>/space", "<Gamepad>/buttonWest");
        pass = Button("Pase", "<Keyboard>/k", "<Gamepad>/buttonSouth");
        longTouch = Button("Toque largo", "<Keyboard>/j", "<Gamepad>/buttonNorth");
        stop = Button("Parar", "<Keyboard>/l", "<Gamepad>/buttonEast");
        reset = Button("Reiniciar", "<Keyboard>/r", "<Gamepad>/start");
        slowMotion = Button("Camara lenta", "<Keyboard>/m", "<Gamepad>/select");
        camera = Button("Camara", "<Keyboard>/v", "<Gamepad>/rightStickPress");
        toggleControl = Button("Control con intencion", "<Keyboard>/i");
        toggleAssist = Button("Toques asistidos", "<Keyboard>/t");
        teammate = Button("Companero", "<Keyboard>/n");
        clear = Button("Limpiar", "<Keyboard>/c");
        previousType = Button("Golpe anterior", "<Gamepad>/dpad/left");
        nextType = Button("Golpe siguiente", "<Gamepad>/dpad/right");
        for (int i = 0; i < typeKeys.Length; i++) typeKeys[i] = Button("Golpe " + (i + 1), "<Keyboard>/" + (i + 1));
    }

    InputAction Button(string name, params string[] bindings)
    {
        InputAction action = map.AddAction(name, InputActionType.Button);
        foreach (string b in bindings) action.AddBinding(b);
        return action;
    }

    void OnEnable()
    {
        if (map == null) Build();   // también tras recompilar con el juego en marcha: las acciones no se conservan
        map.Enable();
    }

    void OnDisable() => map?.Disable();
    void OnDestroy() => map?.Dispose();

    void Update()
    {
        Move = Vector2.ClampMagnitude(move.ReadValue<Vector2>(), 1f);
        Sprint = sprint.IsPressed();
        ShootPressed = shoot.WasPressedThisFrame();
        ShootReleased = shoot.WasReleasedThisFrame();
        PassPressed = pass.WasPressedThisFrame();
        PassReleased = pass.WasReleasedThisFrame();
        TeammatePressed = teammate.WasPressedThisFrame();
        LongTouchPressed = longTouch.WasPressedThisFrame();
        StopPressed = stop.WasPressedThisFrame();
        ResetPressed = reset.WasPressedThisFrame();
        SlowMotionPressed = slowMotion.WasPressedThisFrame();
        CameraPressed = camera.WasPressedThisFrame();
        ToggleControlPressed = toggleControl.WasPressedThisFrame();
        ToggleAssistPressed = toggleAssist.WasPressedThisFrame();
        ClearPressed = clear.WasPressedThisFrame();
        ShotTypeStep = (nextType.WasPressedThisFrame() ? 1 : 0) - (previousType.WasPressedThisFrame() ? 1 : 0);
        ShotTypeKey = -1;
        for (int i = 0; i < typeKeys.Length; i++) if (typeKeys[i].WasPressedThisFrame()) ShotTypeKey = i;
    }
}
