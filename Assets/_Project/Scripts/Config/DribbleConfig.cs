using UnityEngine;

/// <summary>Ajustes de la conducción. Edítalos en Assets/_Project/Resources/Ajustes/Conduccion.asset,
/// también durante Play: al ser un asset, los cambios no se pierden al detener el juego.</summary>
[CreateAssetMenu(menuName = "Fútbol/Ajustes de conducción", fileName = "Conduccion")]
public class DribbleConfig : TuningAsset
{
    public const string AssetName = "Conduccion";

    [Header("Toques")]
    public DribbleController.ContactMode mode = DribbleController.ContactMode.Planificado;
    [Tooltip("Velocidad del balón ya rodando tras cada toque, relativa a la velocidad objetivo del jugador")]
    public float touchFactor = 1.2f;
    [Tooltip("Velocidad mínima (m/s) con la que se empuja el balón al conducir")]
    public float minBallSpeed = 1.5f;
    [Tooltip("Tiempo mínimo (s) entre el final de un toque y el siguiente")]
    public float cooldown = 0.15f;
    [Tooltip("Si el balón ya va en la dirección deseada con este margen (°) y suficiente velocidad, no se toca")]
    public float directionTolerance = 12f;

    [Header("Posesión")]
    [Tooltip("En modo planificado, mientras el jugador conduce, los pies de la animación de carrera no chocan con el balón " +
             "(un jugador real ajusta la zancada para no pisarlo). Los toques los da solo el controlador.")]
    public bool avoidAccidentalContacts = true;
    [Tooltip("Distancia (m) dentro de la cual el balón se considera en posesión")]
    public float possessionRadius = 1.3f;
    [Tooltip("Pie con el que conduce cuando el balón va centrado")]
    public DribbleController.Foot preferredFoot = DribbleController.Foot.Derecho;
    [Tooltip("Desplazamiento lateral (m) del balón respecto al centro del cuerpo: queda delante del pie que conduce")]
    public float laneOffset = 0.12f;
    [Tooltip("Tiempo (s) en que cada toque corrige la desviación lateral del balón respecto a su carril")]
    public float laneSettleTime = 0.8f;

    [Header("Zona de toque (relativa al jugador, en metros)")]
    public float zoneNear = 0.3f;
    [Tooltip("Distancia mínima aceptada si el balón ya está encima y hay que tocarlo de urgencia")]
    public float urgentNear = 0.15f;
    public float zoneFar = 0.8f;
    public float zoneHalfWidth = 0.4f;
    public float maxBallHeight = 0.2f;
    [Tooltip("Ventana de anticipación (s): el toque se planifica entre estos tiempos en el futuro")]
    public float minLeadTime = 0.15f, maxLeadTime = 0.5f;

    [Header("Gesto del pie")]
    [Tooltip("Recorrido del pie antes del contacto (m)")]
    public float backswing = 0.2f;
    public float followThroughTime = 0.15f;
    [Tooltip("Restitución al parar el balón (amortiguar)")]
    [Range(0f, 1f)] public float cushionRestitution = 0.1f;

    [Header("Perfilado para el tiro (mientras se carga)")]
    [Tooltip("Velocidad del balón tras los toques de perfilado, relativa a la del jugador: ~1 lo mantiene a la misma distancia")]
    public float setupTouchFactor = 0.95f;
    [Tooltip("El balón se deja hacia el lado del pie que va a golpear (m)")]
    public float setupLaneOffset = 0.15f;
}
