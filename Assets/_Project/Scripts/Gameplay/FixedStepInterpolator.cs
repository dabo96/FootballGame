using UnityEngine;

/// <summary>
/// Suaviza en pantalla un transform que se mueve en FixedUpdate (el jugador). Al dibujar lo coloca entre los dos
/// últimos pasos y, antes de cualquier otra lógica, le devuelve su pose real: ni la física ni los contactos
/// con el balón notan la diferencia. Usa el mismo retraso (hasta un paso) que la interpolación del balón.
/// </summary>
[DefaultExecutionOrder(-1000)]   // restaurar la pose antes que nadie; aplicar la visual antes que la cámara
public class FixedStepInterpolator : MonoBehaviour
{
    [Tooltip("Si en un paso se mueve más que esto (m) es un teletransporte: no se interpola")]
    public float snapDistance = 1f;

    Vector3 previousPos, currentPos;
    Quaternion previousRot, currentRot;
    bool showingVisual;

    void OnEnable()
    {
        showingVisual = false;
        transform.GetPositionAndRotation(out currentPos, out currentRot);
        previousPos = currentPos;
        previousRot = currentRot;
    }

    void OnDisable() => Restore();

    void FixedUpdate()
    {
        Restore();
        transform.GetPositionAndRotation(out previousPos, out previousRot);   // pose antes de moverse en este paso
    }

    void Update() => Restore();   // el resto de Update también ve la pose real

    void LateUpdate()
    {
        transform.GetPositionAndRotation(out currentPos, out currentRot);
        if ((currentPos - previousPos).sqrMagnitude > snapDistance * snapDistance) { previousPos = currentPos; previousRot = currentRot; }

        float t = Mathf.Clamp01((Time.time - Time.fixedTime) / Time.fixedDeltaTime);
        transform.SetPositionAndRotation(Vector3.Lerp(previousPos, currentPos, t), Quaternion.Slerp(previousRot, currentRot, t));
        showingVisual = true;
    }

    void Restore()
    {
        if (!showingVisual) return;
        showingVisual = false;
        transform.SetPositionAndRotation(currentPos, currentRot);
    }
}
