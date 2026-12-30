using UnityEngine;

/// <summary>Ajustes del movimiento. Edítalos en Assets/_Project/Resources/Ajustes/Movimiento.asset,
/// también durante Play: al ser un asset, los cambios no se pierden al detener el juego.
/// Para un jugador con características propias, duplica el asset y asígnalo en su PlayerMotor.</summary>
[CreateAssetMenu(menuName = "Fútbol/Ajustes de movimiento", fileName = "Movimiento")]
public class PlayerMovementConfig : TuningAsset
{
    public const string AssetName = "Movimiento";

    [Header("Velocidad")]
    [Tooltip("Velocidad de trote (m/s)")]
    public float jogSpeed = 5f;
    [Tooltip("Velocidad de carrera (m/s)")]
    public float sprintSpeed = 8f;

    [Header("Aceleraciones (m/s²)")]
    [Tooltip("Al ganar velocidad")]
    public float acceleration = 20f;
    [Tooltip("Al frenar")]
    public float braking = 25f;
    [Tooltip("Agarre lateral: limita lo cerrado que puede girar. A más velocidad, giro más abierto")]
    public float grip = 22f;

    [Header("Giro del cuerpo")]
    [Tooltip("Grados por segundo")]
    public float turnSpeed = 720f;
    [Tooltip("Grados por segundo al darse la vuelta casi parado")]
    public float pivotTurnSpeed = 1080f;
    [Tooltip("Cuánto se adelanta el cuerpo hacia donde quiere ir mientras aún corre en otra dirección (°)")]
    public float facingLead = 30f;

    [Header("Media vuelta: frena, pivota y sale")]
    [Tooltip("Ángulo entre la carrera y la dirección pedida a partir del cual frena antes de salir (°)")]
    public float reversalAngle = 120f;
    [Tooltip("Velocidad mínima (m/s) para que haya frenada; por debajo gira directamente")]
    public float reversalMinSpeed = 3f;
    [Tooltip("Al frenar, velocidad (m/s) a la que el cuerpo empieza a pivotar")]
    public float pivotSpeed = 3.5f;

    [Header("Animación")]
    [Tooltip("Velocidad real (m/s) a la que los pies no patinan en cada clip, medida en los FBX. Cámbiala si cambias los clips")]
    public float jogClipSpeed = 2.5f;
    public float runClipSpeed = 5.5f;
    [Tooltip("Duración (s) de cada clip")]
    public float jogClipLength = 0.817f, runClipLength = 0.517f;
    [Tooltip("Inclinación máxima del cuerpo hacia donde acelera (°)")]
    [Range(0f, 25f)] public float maxLean = 10f;
}
