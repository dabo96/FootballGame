using UnityEngine;

/// <summary>Ajustes de pase y recepción. Edítalos en Assets/_Project/Resources/Ajustes/Pase.asset,
/// también durante Play: al ser un asset, los cambios no se pierden al detener el juego.</summary>
[CreateAssetMenu(menuName = "Fútbol/Ajustes de pase", fileName = "Pase")]
public class PassConfig : TuningAsset
{
    public const string AssetName = "Pase";

    [Header("Botón")]
    [Tooltip("Una pulsación más corta que esto (s) es un pase normal")]
    public float tapTime = 0.15f;
    [Tooltip("Segundos manteniendo el botón, a partir de ahí, hasta la fuerza máxima")]
    public float chargeTime = 0.6f;
    [Tooltip("Cuánto se recuerda (s) un pase pedido antes de tener el balón: permite pasar de primera")]
    public float buffer = 1f;

    [Header("Destinatario")]
    [Tooltip("Ángulo (°) a cada lado de la dirección pedida en el que busca a un compañero")]
    public float searchAngle = 45f;
    public float maxDistance = 45f;

    [Header("Fuerza")]
    [Tooltip("Velocidad (m/s) con la que el balón llega al compañero: pulsación corta y botón mantenido")]
    public float minArrivalSpeed = 5f, maxArrivalSpeed = 11f;
    [Tooltip("Sin compañero en esa dirección, distancia (m) a la que se queda el balón")]
    public float minFreeDistance = 8f, maxFreeDistance = 30f;
    [Tooltip("Velocidad máxima de salida (m/s)")]
    public float maxLaunchSpeed = 28f;

    [Header("Error humano (aplicado al gesto, nunca al balón)")]
    [Tooltip("Desviación típica (°) de un pase cómodo")]
    public float angleError = 1f;
    [Tooltip("Desviación típica relativa de la velocidad del pie")]
    public float speedError = 0.03f;
    public float weakFootFactor = 1.4f;

    [Header("Recepción")]
    [Tooltip("Si el balón va a pasar a menos de esto (m) y no pides dirección, el jugador se coloca solo para controlarlo")]
    public float receiveRange = 2.5f;
    [Tooltip("Imprecisión del control (°) por cada m/s con el que llega el balón")]
    public float receiveError = 0.3f;
}
