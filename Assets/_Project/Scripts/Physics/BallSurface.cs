using UnityEngine;

/// <summary>
/// Cualquier cosa que el balón pueda tocar: botines, cabeza, pecho, postes, red, guantes del portero…
/// Define cómo responde el contacto y, si se mueve por animación, registra su movimiento para que el
/// balón sepa con qué velocidad lo golpearon y en qué punto.
///
/// En partes del cuerpo: pon este componente en el MISMO GameObject que el collider (p. ej. una BoxCollider
/// con forma de botín colgada del hueso del pie), activa trackMotion y pon el Animator en
/// Update Mode = Fixed (Animate Physics en versiones anteriores a Unity 6).
/// </summary>
[DefaultExecutionOrder(-100)]   // registrar la pose antes de que el balón simule
public class BallSurface : MonoBehaviour
{
    [Tooltip("Restitución. Empeine ≈ 0.5, pecho amortiguando ≈ 0.2, poste ≈ 0.7, red ≈ 0.1")]
    [Range(0f, 1f)] public float restitution = 0.5f;
    [Tooltip("Fricción de Coulomb con el balón. Botín ≈ 0.5–0.7")]
    public float friction = 0.5f;
    [Tooltip("Masa efectiva (kg) del segmento que golpea. Pierna en un tiro ≈ 1.5–3. 0 = infinita")]
    public float effectiveMass = 0f;
    [Tooltip("Registrar el movimiento de este transform (activar en partes animadas)")]
    public bool trackMotion = false;

    Vector3 prevPos, currPos;
    Quaternion prevRot, currRot;
    Vector3 linearVelocity, angularVelocity;

    public float InverseMass => effectiveMass > 0f ? 1f / effectiveMass : 0f;
    public Vector3 LinearVelocity => linearVelocity;

    void OnEnable()
    {
        currPos = prevPos = transform.position;
        currRot = prevRot = transform.rotation;
        linearVelocity = angularVelocity = Vector3.zero;
    }

    void FixedUpdate()
    {
        if (!trackMotion) return;
        float dt = Time.fixedDeltaTime;
        prevPos = currPos; prevRot = currRot;
        currPos = transform.position; currRot = transform.rotation;

        linearVelocity = (currPos - prevPos) / dt;

        (currRot * Quaternion.Inverse(prevRot)).ToAngleAxis(out float angleDeg, out Vector3 axis);
        if (angleDeg > 180f) angleDeg -= 360f;
        bool valid = float.IsFinite(axis.x) && float.IsFinite(axis.y) && float.IsFinite(axis.z) && Mathf.Abs(angleDeg) > 1e-4f;
        angularVelocity = valid ? axis.normalized * (angleDeg * Mathf.Deg2Rad / dt) : Vector3.zero;
    }

    /// <summary>Pose interpolada dentro del último paso (t ∈ [0,1]). Evita que un pie a 20 m/s,
    /// que avanza 20 cm por paso, atraviese el balón sin tocarlo.</summary>
    public void PoseAt(float t, out Vector3 pos, out Quaternion rot)
    {
        if (!trackMotion) { pos = transform.position; rot = transform.rotation; return; }
        pos = Vector3.Lerp(prevPos, currPos, t);
        rot = Quaternion.Slerp(prevRot, currRot, t);
    }

    /// <summary>Velocidad del punto de contacto, incluida la rotación del segmento (p. ej. el pie girando con el tobillo).</summary>
    public Vector3 PointVelocity(Vector3 point, Vector3 poseCenter) =>
        trackMotion ? linearVelocity + Vector3.Cross(angularVelocity, point - poseCenter) : Vector3.zero;
}
