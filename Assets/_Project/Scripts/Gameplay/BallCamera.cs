using UnityEngine;

/// <summary>Cámara de pruebas que sigue al balón desde atrás con suavizado.</summary>
public class BallCamera : MonoBehaviour
{
    public Transform target;
    [Tooltip("Desplazamiento en coordenadas de mundo respecto al balón")]
    public Vector3 offset = new Vector3(0f, 3f, -8f);
    public float smoothTime = 0.25f;

    Vector3 velocity;

    void LateUpdate()
    {
        if (target == null) return;
        Vector3 desired = target.position + offset;
        transform.position = Vector3.SmoothDamp(transform.position, desired, ref velocity, smoothTime);
        transform.LookAt(target.position + Vector3.up * 0.5f);
    }
}
