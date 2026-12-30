using UnityEngine;

/// <summary>
/// Cámara que sigue al jugador o al balón con suavizado.
///  - Detras: desde atrás, apuntando al objetivo.
///  - Lateral: desde la banda, como en una transmisión. El ángulo es fijo y solo se desplaza, así que se aprecian
///    bien el arranque y la frenada. La portería norte queda a la derecha de la pantalla.
/// </summary>
public class BallCamera : MonoBehaviour
{
    public enum View { Detras, Lateral }

    public Transform target;
    public View view = View.Detras;
    [Tooltip("Detrás: desplazamiento en coordenadas de mundo respecto al objetivo")]
    public Vector3 offset = new Vector3(0f, 3f, -8f);
    [Tooltip("Lateral: distancia hacia la banda y altura (m)")]
    public float sideDistance = 14f, sideHeight = 7f;
    public float smoothTime = 0.25f;

    Vector3 velocity;

    /// <summary>Hacia dónde es "arriba" y "derecha" en el césped según la vista, para que los controles sigan a la pantalla.</summary>
    public Vector3 InputForward => view == View.Lateral ? Vector3.left : Vector3.forward;
    public Vector3 InputRight => view == View.Lateral ? Vector3.forward : Vector3.right;

    Vector3 Offset => view == View.Lateral ? new Vector3(sideDistance, sideHeight, 0f) : offset;

    /// <summary>Cambia de vista y coloca la cámara al instante.</summary>
    public void SetView(View newView)
    {
        view = newView;
        velocity = Vector3.zero;
        if (target == null) return;
        transform.position = target.position + Offset;
        Aim();
    }

    void LateUpdate()
    {
        if (target == null) return;
        transform.position = Vector3.SmoothDamp(transform.position, target.position + Offset, ref velocity, smoothTime);
        Aim();
    }

    void Aim()
    {
        if (view == View.Lateral) transform.rotation = Quaternion.LookRotation(Vector3.up * 0.9f - Offset, Vector3.up);
        else transform.LookAt(target.position + Vector3.up * 0.5f);
    }
}
