using UnityEngine;

/// <summary>Ajustes del movimiento. Edítalos en Assets/_Project/Resources/Ajustes/Movimiento.asset,
/// también durante Play: al ser un asset, los cambios no se pierden al detener el juego.</summary>
[CreateAssetMenu(menuName = "Fútbol/Ajustes de movimiento", fileName = "Movimiento")]
public class PlayerMovementConfig : TuningAsset
{
    public const string AssetName = "Movimiento";

    // Valores iniciales: los que tenía guardados la escena PruebaConduccion
    [Tooltip("Velocidad de trote (m/s). Con personaje: ajústala hasta que los pies no patinen")]
    public float jogSpeed = 5f;
    [Tooltip("Velocidad de carrera (m/s)")]
    public float sprintSpeed = 8f;
    [Tooltip("m/s²")]
    public float acceleration = 12f;
    [Tooltip("Grados por segundo")]
    public float turnSpeed = 720f;
}
