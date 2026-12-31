using System;
using UnityEngine;

/// <summary>
/// Física de balón de fútbol con integrador propio (PhysX no mueve el balón).
///  - Aire: gravedad, arrastre con crisis de arrastre, efecto Magnus, frenado aerodinámico del giro, viento.
///  - Césped: rebote, deslizamiento → rodadura por fricción de Coulomb, resistencia a la rodadura, fricción de pivote.
///  - Contactos: impulso en el punto de contacto con restitución y fricción, así que DÓNDE y a QUÉ VELOCIDAD
///    toca el pie determina dirección, potencia y efecto sin ninguna regla de "jugabilidad".
///
/// Configuración:
///  - Pon el balón en una capa "Ball" y en Project Settings > Physics desmarca Ball contra todas las capas
///    (las consultas siguen funcionando; así PhysX no aplica contactos dobles).
///  - Escala (1,1,1). El suelo NO va en obstacleMask: el césped se trata analíticamente en groundHeight.
///  - Recomendado: Time.fixedDeltaTime = 0.01.
/// </summary>
[DefaultExecutionOrder(50)]   // siempre después de los jugadores: todos predicen desde el mismo instante
[RequireComponent(typeof(SphereCollider), typeof(Rigidbody))]
public class BallPhysics : MonoBehaviour
{
    [Serializable]
    public struct State
    {
        public Vector3 position, velocity, angularVelocity;
        public Quaternion rotation;
        public bool grounded;
    }

    [Header("Balón (talla 5)")]
    [Tooltip("kg — reglamento: 0.41–0.45")]
    public float mass = 0.43f;
    [Tooltip("m — circunferencia 68–70 cm")]
    public float radius = 0.11f;
    [Tooltip("I = k·m·r². Cáscara delgada = 2/3, esfera maciza = 2/5")]
    public float inertiaFactor = 2f / 3f;

    [Header("Aire")]
    [Tooltip("kg/m³ — 1.225 a nivel del mar y 15 °C; baja con la altitud (en La Paz ronda 0.8)")]
    public float airDensity = 1.225f;
    [Tooltip("m/s, en coordenadas de mundo")]
    public Vector3 wind = Vector3.zero;
    [Tooltip("Cd según velocidad relativa al aire (m/s). La caída entre ~10 y ~15 m/s es la crisis de arrastre")]
    public AnimationCurve dragCoefficient = new AnimationCurve(
        new Keyframe(0f, 0.45f), new Keyframe(10f, 0.45f),
        new Keyframe(15f, 0.22f), new Keyframe(40f, 0.24f));
    [Tooltip("Cl según parámetro de giro S = r·|ω| / |v|")]
    public AnimationCurve liftCoefficient = new AnimationCurve(
        new Keyframe(0f, 0f, 1f, 1f), new Keyframe(0.3f, 0.3f, 1f, 0.07f), new Keyframe(1f, 0.35f, 0.07f, 0f));
    [Tooltip("Momento aerodinámico que frena el giro: τ = -c·ρ·r⁵·|ω|·ω")]
    public float spinDamping = 0.5f;

    [Header("Césped")]
    public float groundHeight = 0f;
    [Tooltip("Restitución vertical. Calibración: soltado desde 2 m debería rebotar ~0.6–0.85 m")]
    [Range(0f, 1f)] public float grassRestitution = 0.65f;
    [Tooltip("Fricción de deslizamiento balón–césped (Coulomb). Césped mojado: más baja")]
    public float grassFriction = 0.5f;
    [Tooltip("Resistencia a la rodadura (desaceleración ≈ μr·g). Césped alto o seco: más alta")]
    public float rollingResistance = 0.1f;
    [Tooltip("Frena el giro alrededor de la vertical mientras el balón toca el suelo")]
    public float pivotFriction = 0.3f;

    [Header("Obstáculos (postes, red, jugadores…)")]
    [Tooltip("No incluyas el suelo ni la capa del balón")]
    public LayerMask obstacleMask = ~0;
    [Tooltip("Margen extra para captar partes del cuerpo que se acercan rápido durante el paso")]
    public float candidateMargin = 0.35f;
    [Range(0f, 1f)] public float defaultRestitution = 0.5f;
    public float defaultFriction = 0.4f;

    [Header("Simulación")]
    [Tooltip("Subpasos por FixedUpdate. Con 0.01 s y 8 subpasos, un tiro a 35 m/s avanza ~4 cm por subpaso")]
    [Min(1)] public int substeps = 8;
    [Tooltip("Por debajo de esta velocidad normal (m/s) el contacto no rebota (evita temblores en reposo)")]
    public float restingSpeed = 0.3f;

    /// <summary>Se dispara en cada contacto con un obstáculo: (collider, punto, impulso sobre el balón).
    /// Un balón apoyado contra un poste lo dispara cada subpaso con impulsos pequeños: filtra por magnitud.</summary>
    public event Action<Collider, Vector3, Vector3> Touched;

    public State CurrentState => state;
    /// <summary>Último jugador que tocó el balón (null si nadie desde que se colocó).</summary>
    public Transform LastTouch { get; private set; }
    /// <summary>A quién va dirigido el pase en curso; se borra con el siguiente toque.</summary>
    [NonSerialized] public Transform intendedReceiver;
    public float Inertia => inertiaFactor * mass * radius * radius;
    float Area => Mathf.PI * radius * radius;

    State state;
    Rigidbody rb;
    SphereCollider sphere;
    readonly Collider[] candidates = new Collider[32];
    int candidateCount;
    readonly Vector3[] gizmoPoints = new Vector3[150];

    void Awake()
    {
        rb = GetComponent<Rigidbody>();
        rb.isKinematic = true;
        rb.interpolation = RigidbodyInterpolation.Interpolate;
        sphere = GetComponent<SphereCollider>();
        sphere.center = Vector3.zero;
        sphere.radius = radius;
        if (transform.lossyScale != Vector3.one)
            Debug.LogWarning("BallPhysics: usa escala (1,1,1); el radio se define en el componente.", this);
        state.position = transform.position;
        state.rotation = transform.rotation;
    }

    void FixedUpdate()
    {
        float dt = Time.fixedDeltaTime;
        float h = dt / substeps;

        // Candidatos a contacto a lo largo de todo el paso
        Vector3 end = state.position + state.velocity * dt;
        candidateCount = Physics.OverlapCapsuleNonAlloc(state.position, end, radius + candidateMargin,
                                                        candidates, obstacleMask, QueryTriggerInteraction.Ignore);
        for (int i = 0; i < substeps; i++)
        {
            Integrate(ref state, h);
            ResolveObstacles(ref state, (i + 1f) / substeps);
        }
        rb.MovePosition(state.position);
        rb.MoveRotation(state.rotation);
    }

    // ───────────────────────────── Integración ─────────────────────────────

    /// <summary>Un subpaso: aire + gravedad, Euler semi-implícito y contacto con el césped.
    /// No consulta la escena, así que también sirve para predecir trayectorias (IA, porteros).</summary>
    public void Integrate(ref State s, float dt)
    {
        Vector3 force = mass * Physics.gravity;

        Vector3 vRel = s.velocity - wind;
        float speed = vRel.magnitude;
        float w = s.angularVelocity.magnitude;

        if (speed > 1e-4f)
        {
            float q = 0.5f * airDensity * Area * speed;                       // ½·ρ·A·|v|
            force -= q * dragCoefficient.Evaluate(speed) * vRel;              // arrastre: ½ρA·Cd·|v|·v
            if (w > 1e-4f)
            {
                float cl = liftCoefficient.Evaluate(radius * w / speed);
                force += q * cl * Vector3.Cross(s.angularVelocity / w, vRel);  // Magnus: ½ρA·Cl·|v|²·(ω̂ × v̂)
            }
        }
        float r5 = radius * radius * radius * radius * radius;
        Vector3 torque = -spinDamping * airDensity * r5 * w * s.angularVelocity;

        s.velocity += force / mass * dt;
        s.angularVelocity += torque / Inertia * dt;
        s.position += s.velocity * dt;

        float wNew = s.angularVelocity.magnitude;
        if (wNew > 1e-6f)
            s.rotation = Quaternion.AngleAxis(wNew * dt * Mathf.Rad2Deg, s.angularVelocity / wNew) * s.rotation;

        GroundContact(ref s);
    }

    void GroundContact(ref State s)
    {
        float penetration = groundHeight + radius - s.position.y;
        if (penetration < 0f) { s.grounded = false; return; }
        s.grounded = true;
        s.position.y += penetration;

        Vector3 n = Vector3.up;
        Vector3 J = ResolveContact(ref s, n, Vector3.zero, 0f, grassRestitution, grassFriction, restingSpeed);
        float jn = Vector3.Dot(J, n);
        if (jn <= 0f) return;

        // Resistencia a la rodadura: el césped se deforma y frena en proporción a la carga normal.
        // Se escalan juntos velocidad tangencial y giro tangencial para no romper la condición de rodadura.
        Vector3 vt = s.velocity - Vector3.Dot(s.velocity, n) * n;
        float vtMag = vt.magnitude;
        Vector3 wn = Vector3.Dot(s.angularVelocity, n) * n;
        Vector3 wt = s.angularVelocity - wn;
        if (vtMag > 1e-5f)
        {
            float k = Mathf.Max(0f, vtMag - rollingResistance * jn / mass) / vtMag;
            s.velocity += vt * (k - 1f);
            wt *= k;
        }

        // Fricción de pivote: el giro alrededor de la normal se pierde rápido sobre el pasto
        float wnMag = wn.magnitude;
        if (wnMag > 1e-5f)
            wn *= Mathf.Max(0f, wnMag - pivotFriction * radius * jn / Inertia) / wnMag;

        s.angularVelocity = wt + wn;

        // Reposo
        if (vtMag < 0.02f && s.angularVelocity.sqrMagnitude < 0.01f)
        {
            s.velocity = Vector3.zero;
            s.angularVelocity = Vector3.zero;
        }
    }

    // ───────────────────────────── Contactos ─────────────────────────────

    /// <summary>
    /// Contacto por impulso con restitución y fricción de Coulomb que acopla traslación y giro.
    /// n: normal unitaria apuntando hacia el balón. surfaceVelocity: velocidad del otro cuerpo en el punto de contacto.
    /// invOtherMass: 1/masa efectiva del otro cuerpo (0 = inamovible). Devuelve el impulso aplicado al balón.
    /// </summary>
    public Vector3 ResolveContact(ref State s, Vector3 n, Vector3 surfaceVelocity, float invOtherMass,
                                  float restitution, float friction, float restSpeed)
    {
        Vector3 rc = -radius * n;                                                  // centro → punto de contacto
        Vector3 vc = s.velocity + Vector3.Cross(s.angularVelocity, rc) - surfaceVelocity;
        float vn = Vector3.Dot(vc, n);
        if (vn >= 0f) return Vector3.zero;                                         // ya se separan
        if (-vn < restSpeed) restitution = 0f;

        float invM = 1f / mass;
        float jn = -(1f + restitution) * vn / (invM + invOtherMass);
        Vector3 J = jn * n;

        Vector3 vt = vc - vn * n;
        float vtMag = vt.magnitude;
        if (vtMag > 1e-5f)
        {
            // Impulso que anularía el deslizamiento, limitado por Coulomb (μ·Jn)
            float invMt = invM + radius * radius / Inertia + invOtherMass;
            float jt = Mathf.Min(vtMag / invMt, friction * jn);
            J -= jt * (vt / vtMag);
        }

        s.velocity += J * invM;
        s.angularVelocity += Vector3.Cross(rc, J) / Inertia;
        return J;
    }

    void ResolveObstacles(ref State s, float t)
    {
        for (int i = 0; i < candidateCount; i++)
        {
            Collider other = candidates[i];
            if (other == null || other == sphere || !other.enabled) continue;

            BallSurface surface = other.GetComponent<BallSurface>();
            if (surface == null) surface = other.GetComponentInParent<BallSurface>();   // material compartido (p. ej. portería)
            bool animated = surface != null && surface.trackMotion && surface.gameObject == other.gameObject;

            Vector3 otherPos; Quaternion otherRot;
            if (animated) surface.PoseAt(t, out otherPos, out otherRot);
            else { otherPos = other.transform.position; otherRot = other.transform.rotation; }

            if (!Physics.ComputePenetration(sphere, s.position, s.rotation, other, otherPos, otherRot,
                                            out Vector3 n, out float depth)) continue;

            s.position += n * depth;
            Vector3 contactPoint = s.position - n * radius;

            Rigidbody body = other.attachedRigidbody;
            bool dynamicBody = body != null && !body.isKinematic;
            Vector3 surfaceVel; float invOther;
            if (animated)         { surfaceVel = surface.PointVelocity(contactPoint, otherPos); invOther = surface.InverseMass; }
            else if (dynamicBody) { surfaceVel = body.GetPointVelocity(contactPoint);          invOther = 1f / body.mass; }
            else                  { surfaceVel = Vector3.zero;                                 invOther = 0f; }

            float e  = surface != null ? surface.restitution : defaultRestitution;
            float mu = surface != null ? surface.friction    : defaultFriction;

            Vector3 J = ResolveContact(ref s, n, surfaceVel, invOther, e, mu, restingSpeed);
            if (J == Vector3.zero) continue;
            if (J.sqrMagnitude > 0.0025f)   // roces aparte
            {
                Animator owner = other.GetComponentInParent<Animator>();
                RegisterTouch(owner != null ? owner.transform : null);
            }
            if (dynamicBody && !animated) body.AddForceAtPosition(-J, contactPoint, ForceMode.Impulse);
            Touched?.Invoke(other, contactPoint, J);
        }
    }

    // ───────────────────────────── API pública ─────────────────────────────

    /// <summary>Golpe con un "pie virtual": útil para pruebas o para un sistema de tiro sin colliders.</summary>
    public Vector3 Strike(Vector3 contactNormal, Vector3 footVelocity, float footEffectiveMass,
                          float restitution, float friction, Transform by = null)
    {
        float invOther = footEffectiveMass > 0f ? 1f / footEffectiveMass : 0f;
        Vector3 J = ResolveContact(ref state, contactNormal.normalized, footVelocity, invOther, restitution, friction, 0f);
        if (J != Vector3.zero) RegisterTouch(by);
        return J;
    }

    /// <summary>Balón bajo la suela: rueda con el pie hacia 'velocity', con un cambio máximo por llamada (m/s).
    /// Es un contacto sostenido, no un golpe. Devuelve el impulso aplicado.</summary>
    public Vector3 RollUnderFoot(Vector3 velocity, float maxChange, Transform by = null)
    {
        RegisterTouch(by);
        Vector3 before = state.velocity;
        Vector3 h = Vector3.MoveTowards(new Vector3(before.x, 0f, before.z), new Vector3(velocity.x, 0f, velocity.z), maxChange);
        state.velocity = new Vector3(h.x, Mathf.Min(before.y, 0f), h.z);
        state.angularVelocity = Vector3.Cross(Vector3.up, h) / radius;
        return mass * (state.velocity - before);
    }

    /// <summary>El balón, casi quieto, pasa a ser de este jugador sin llegar a tocarlo.</summary>
    public void Claim(Transform by) => RegisterTouch(by);

    void RegisterTouch(Transform by)
    {
        intendedReceiver = null;
        if (by != null) LastTouch = by;
    }

    public void Teleport(Vector3 position)
    {
        LastTouch = intendedReceiver = null;
        state = default;
        state.position = position;
        state.rotation = transform.rotation;
        rb.position = position;
        transform.position = position;
    }

    /// <summary>Simula hacia adelante sin tocar la escena (sin obstáculos). Ideal para IA y porteros.</summary>
    public void PredictTrajectory(State start, Vector3[] points, float interval = 0.02f)
    {
        float h = Time.fixedDeltaTime / substeps;
        int inner = Mathf.Max(1, Mathf.RoundToInt(interval / h));
        for (int i = 0; i < points.Length; i++)
        {
            for (int k = 0; k < inner; k++) Integrate(ref start, h);
            points[i] = start.position;
        }
    }

    void OnDrawGizmosSelected()
    {
        if (!Application.isPlaying) return;
        PredictTrajectory(state, gizmoPoints);
        Gizmos.color = Color.cyan;
        Vector3 prev = state.position;
        foreach (Vector3 p in gizmoPoints) { Gizmos.DrawLine(prev, p); prev = p; }
    }
}
