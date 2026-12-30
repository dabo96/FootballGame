using UnityEngine;

/// <summary>Ajustes de la conducción. Edítalos en Assets/_Project/Resources/Ajustes/Conduccion.asset,
/// también durante Play: al ser un asset, los cambios no se pierden al detener el juego.</summary>
[CreateAssetMenu(menuName = "Fútbol/Ajustes de conducción", fileName = "Conduccion")]
public class DribbleConfig : TuningAsset
{
    public const string AssetName = "Conduccion";

    [Header("Toques")]
    public DribbleController.ContactMode mode = DribbleController.ContactMode.Planificado;
    [Tooltip("Distancia (m) entre el cuerpo y el balón al trotar y al esprintar. Más corta = más pegado al pie")]
    public float jogDistance = 0.45f, sprintDistance = 0.6f;
    [Tooltip("Tiempo (s) entre toques al trotar y al esprintar: cada toque deja el balón donde estará el jugador al cabo de ese tiempo")]
    public float jogInterval = 0.6f, sprintInterval = 0.55f;
    [Tooltip("Tiempo (s) para volver a alcanzar el balón después de un toque de giro")]
    public float turnInterval = 0.45f;
    [Tooltip("Cambio máximo de velocidad del balón en un toque (m/s). Con menos, los giros a tope necesitan más toques")]
    public float maxBallChange = 11f;
    [Tooltip("Imprecisión típica del toque al trotar y al esprintar (°)")]
    public float jogError = 0.8f, sprintError = 2f;
    [Tooltip("Tiempo mínimo (s) entre el final de un toque y el siguiente")]
    public float cooldown = 0.15f;

    [Header("Cambio de dirección")]
    [Tooltip("Si la dirección pedida cambia más que esto (°), se cancela el toque en curso y se planifica otro")]
    public float directionTolerance = 12f;
    [Tooltip("Preparación mínima (s) de un toque de giro. Menos = más respuesta; más = gesto más visible")]
    public float turnLeadTime = 0.1f;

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

    [Header("Zona de toque (relativa al jugador, en metros)")]
    public float zoneNear = 0.3f;
    public float zoneFar = 0.8f;
    public float zoneHalfWidth = 0.4f;
    public float maxBallHeight = 0.2f;
    [Tooltip("Distancia máxima (m) a la que el pie llega al balón en cualquier dirección que no sea detrás")]
    public float reach = 0.85f;
    [Tooltip("Ventana de anticipación (s): el toque se planifica entre estos tiempos en el futuro")]
    public float minLeadTime = 0.15f, maxLeadTime = 0.5f;

    [Header("Parar el balón (suela)")]
    [Tooltip("Al detenerse, pisa el balón cuando el jugador va más lento que esto (m/s)")]
    public float trapSpeed = 3f;
    [Tooltip("Distancia (m) delante del cuerpo a la que deja el balón pisado")]
    public float trapDistance = 0.38f;
    [Tooltip("Tiempo (s) que mantiene el pie sobre el balón después de quedar quieto")]
    public float trapHold = 0.35f;

    [Header("Gesto del pie")]
    [Tooltip("Cuánto puede apartarse el pie de su animación para llegar al balón (m). Más = llega siempre; menos = más natural")]
    public float maxFootCorrection = 0.4f;
    [Tooltip("Recorrido del pie antes del contacto (m)")]
    public float backswing = 0.2f;
    public float followThroughTime = 0.15f;
    [Tooltip("Restitución al parar el balón (amortiguar)")]
    [Range(0f, 1f)] public float cushionRestitution = 0.1f;

    [Header("Perfilado para el tiro (mientras se carga)")]
    [Tooltip("El balón se deja hacia el lado del pie que va a golpear (m)")]
    public float setupLaneOffset = 0.15f;
}
