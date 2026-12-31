using UnityEngine;

/// <summary>Ajustes del tiro. Edítalos en Assets/_Project/Resources/Ajustes/Tiro.asset,
/// también durante Play: al ser un asset, los cambios no se pierden al detener el juego.</summary>
[CreateAssetMenu(menuName = "Fútbol/Ajustes de tiro", fileName = "Tiro")]
public class ShotConfig : TuningAsset
{
    public const string AssetName = "Tiro";

    [Header("Tipos de golpe (valores iniciales validados con el modelo físico; ajustables)")]
    public ShotController.ShotType[] types =
    {
        //            nombre      superficie            vMin vMax  elev  lado barrido  vert  zona    tronco cadera lateral
        new ShotController.ShotType("Potente",  ShotController.FootSurface.Empeine,  14f, 27f, 11f,  0f,   0f,   0f, 0.07f,   -6f,    0f,   6f),
        new ShotController.ShotType("Colocado", ShotController.FootSurface.Interior,  9f, 19f, 10f,  0f,   0f,   0f, 0.05f,    0f,   35f,   8f),
        new ShotController.ShotType("Comba",    ShotController.FootSurface.Interior, 11f, 22f, 15f, -2f,  25f,   0f, 0.05f,    5f,   40f,  12f),
        new ShotController.ShotType("Exterior", ShotController.FootSurface.Exterior, 11f, 22f, 13f,  2f, -25f,   0f, 0.06f,    0f,  -20f,   4f),
        new ShotController.ShotType("Picado",   ShotController.FootSurface.Empeine,   7f, 15f, 38f,  0f,   0f, -22f, 0.09f,   15f,    0f,   6f),
    };

    [Header("Carga")]
    [Tooltip("Segundos manteniendo Espacio para llegar a potencia máxima")]
    public float chargeTime = 1f;

    [Header("Puntería (lo que intenta el jugador; el resultado lo decide el golpe)")]
    [Tooltip("Con el arco delante, la dirección elige el palo y la potencia la altura. Sin esto, tira recto hacia donde apuntas")]
    public bool aimAtGoal = true;
    [Tooltip("Distancia máxima (m) a la que busca el arco")] public float goalAimDistance = 40f;
    [Tooltip("Margen (m) entre el palo y el punto al que apunta")] public float postMargin = 0.7f;
    [Tooltip("Altura (m) a la que apunta con potencia mínima, con la de 'potencia segura' y con la máxima (se va por encima)")]
    public float lowHeight = 0.3f, safeHeight = 1.8f, wildHeight = 3.4f;
    [Tooltip("Por encima de esta potencia el tiro tiende a irse alto")] [Range(0.4f, 1f)] public float safePower = 0.75f;
    [Tooltip("Cuánto (°) puede tirar hacia un lado sin girar el cuerpo")] public float maxOpenBody = 40f;
    [Tooltip("Segundos que recuerda el tiro pedido si todavía no llega al balón")] public float buffer = 1f;

    [Header("Ventana de golpeo (relativa al jugador, m)")]
    public float strikeNear = 0.15f, strikeFar = 0.75f;
    [Tooltip("Lateral aceptable del balón hacia el lado del pie que golpea")]
    public float strikeInner = -0.15f, strikeOuter = 0.45f;
    public float minLeadTime = 0.2f, maxLeadTime = 1.2f;

    [Header("Colocación del cuerpo")]
    [Tooltip("Posición del cuerpo respecto al balón en el contacto: detrás (m) y hacia el lado del pie de apoyo (m)")]
    public float bodyBack = 0.35f, bodySide = 0.12f;

    [Header("Postura (el cuerpo se acomoda para que la pierna llegue al gesto)")]
    public bool adjustPosture = true;
    [Tooltip("Fracción del largo de la pierna que se considera alcanzable con comodidad")]
    [Range(0.8f, 1f)] public float reachFraction = 0.94f;
    [Tooltip("Máximo que baja la cadera doblando la pierna de apoyo (m)")] public float maxLowering = 0.25f;
    [Tooltip("Máximo que el cuerpo se adelanta hacia el balón (m)")] public float maxBodyShift = 0.15f;

    [Header("Gesto")]
    [Tooltip("Recorrido curvo del pie en el swing (m), desde atrás y arriba hasta el punto más bajo")] public float swingLength = 0.5f;
    [Tooltip("Tramo recto final antes del contacto (m): el pie llega al balón en línea recta, en la dirección del golpe")]
    public float straightLength = 0.22f;
    public float followThroughTime = 0.25f;
    [Tooltip("Pie de apoyo: separación lateral del balón y retraso (m)")] public float plantSide = 0.28f, plantBack = 0.05f;

    [Header("Error humano (aplicado al gesto, nunca al balón)")]
    public bool humanError = true;
    [Tooltip("Desviación típica de la dirección del contacto y del pie (°) con potencia baja y en condiciones ideales")]
    public float angleError = 0.8f;
    [Tooltip("Desviación típica relativa de la velocidad del pie")]
    public float speedError = 0.03f;
    [Tooltip("Desviación típica del instante de contacto (s): con el balón en movimiento cambia dónde se golpea")]
    public float timingError = 0.006f;
    public float weakFootFactor = 1.7f;

    [Header("Precisión del contacto")]
    [Tooltip("Subpasos del balón durante el golpe (más = contacto más exacto con pies rápidos)")]
    public int shotSubsteps = 24;
}
