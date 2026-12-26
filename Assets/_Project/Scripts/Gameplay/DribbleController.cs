using UnityEngine;

/// <summary>
/// Conducción con intención para un personaje Humanoid.
///  1. Planifica: predice la trayectoria del balón y busca el momento en que entra en la zona de toque
///     delante del jugador. Elige pie (el del lado del balón) y superficie (interior, exterior o empeine)
///     según hacia dónde hay que empujarlo.
///  2. Física inversa: con el mismo modelo de impulso de BallPhysics despeja la velocidad que debe llevar
///     el pie para que el balón salga con la velocidad deseada (dirección del joystick × factor).
///  3. IK: lleva el pie al punto de contacto con preparación, golpe y acompañamiento.
/// Modos de contacto:
///  - Planificado: el impulso se aplica en el instante previsto con el modelo físico (fiable, para jugar).
///  - Físico puro: el impulso lo genera el collider del pie movido por IK (para medir qué tan fiel es la IK).
/// Requiere que la capa del Animator Controller tenga activado "IK Pass" (la herramienta lo activa).
/// </summary>
[RequireComponent(typeof(Animator))]
public class DribbleController : MonoBehaviour
{
    public enum Foot { Derecho, Izquierdo }
    public enum FootSurface { Interior, Exterior, Empeine }
    public enum ContactMode { Planificado, FisicoPuro }

    public BallPhysics ball;
    public DribbleDemo demo;

    [Header("Control")]
    public bool controlEnabled = true;
    public ContactMode mode = ContactMode.Planificado;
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
    public Foot preferredFoot = Foot.Derecho;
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

    public struct TouchReport
    {
        public bool valid, finished, contacted;
        public string description;
        public Vector3 planned, actual;
    }

    public TouchReport LastReport => report;
    public bool IsTouching => touching;
    /// <summary>Mientras es true (p. ej. durante un tiro) el controlador no planifica ni mueve los pies.</summary>
    [System.NonSerialized] public bool suspended;
    /// <summary>
    /// Lo activa el ShotController mientras se carga un tiro: no se dan toques nuevos (el jugador se acerca al balón
    /// para tirar en lugar de seguir empujándolo), pero se mantiene la protección contra choques accidentales.
    /// </summary>
    [System.NonSerialized] public bool holdTouches;
    /// <summary>Pie con el que se va a tirar (lo fija el ShotController al empezar a cargar).</summary>
    [System.NonSerialized] public Foot setupFoot = Foot.Derecho;

    [Header("Perfilado para el tiro (mientras se carga)")]
    [Tooltip("Velocidad del balón tras los toques de perfilado, relativa a la del jugador: ~1 lo mantiene a la misma distancia")]
    public float setupTouchFactor = 0.95f;
    [Tooltip("El balón se deja hacia el lado del pie que va a golpear (m)")]
    public float setupLaneOffset = 0.15f;
    public bool InPossession => inPossession;

    Animator animator;
    BallSurface rightFoot, leftFoot;
    Collider rightFootCol, rightShinCol, rightInstepCol, leftFootCol, leftShinCol, leftInstepCol;

    bool touching, struck, cushion;
    Foot foot = Foot.Derecho;
    FootSurface surface;
    float tStart, tSwing, tContact, tEnd, lastEnd = -10f;
    Vector3 desiredVelocity, footVelocity, ankleAtContact, swingStart, startLocal;
    Quaternion footRotation;
    TouchReport report;
    bool inPossession, measuring;

    // ───────────────────────────── Ciclo de vida ─────────────────────────────

    void Awake()
    {
        animator = GetComponent<Animator>();
        foreach (Transform t in GetComponentsInChildren<Transform>(true))
        {
            switch (t.name)
            {
                case "Contacto_Pie derecho": rightFootCol = t.GetComponent<Collider>(); rightFoot = t.GetComponent<BallSurface>(); break;
                case "Contacto_Pie izquierdo": leftFootCol = t.GetComponent<Collider>(); leftFoot = t.GetComponent<BallSurface>(); break;
                case "Contacto_Espinilla derecha": rightShinCol = t.GetComponent<Collider>(); break;
                case "Contacto_Espinilla izquierda": leftShinCol = t.GetComponent<Collider>(); break;
                case "Contacto_Empeine derecho": rightInstepCol = t.GetComponent<Collider>(); break;
                case "Contacto_Empeine izquierdo": leftInstepCol = t.GetComponent<Collider>(); break;
            }
        }
        if (rightFoot == null || leftFoot == null)
            Debug.LogWarning("DribbleController: no encontré los colliders de los pies. Ejecuta Fútbol > 4. Configurar jugador animado.", this);
    }

    void Start()
    {
        if (ball != null) ball.Touched += OnBallTouched;
    }

    void OnDestroy()
    {
        if (ball != null) ball.Touched -= OnBallTouched;
    }

    void FixedUpdate()
    {
        if (ball == null || demo == null || rightFoot == null || leftFoot == null) return;
        float now = Time.fixedTime;
        if (suspended)
        {
            if (touching) { touching = false; lastEnd = now; }
            measuring = false;
            inPossession = false;
            SetLegColliders(Foot.Derecho, true);
            SetLegColliders(Foot.Izquierdo, true);
            return;
        }
        UpdatePossession();
        if (measuring) MeasureResult(now);
        if (touching) { UpdateTouch(now); return; }
        if (!controlEnabled || now - lastEnd < cooldown) return;
        TryPlan(now);
    }

    // ───────────────────────────── 1. Planificación ─────────────────────────────

    void TryPlan(float now)
    {
        BallPhysics.State s = ball.CurrentState;
        Vector3 inputDir = demo.InputDirection;
        bool wantsStop = inputDir.sqrMagnitude < 0.01f;
        if (wantsStop && Flat(s.velocity).magnitude < 0.4f) return;   // ya está controlado

        Vector3 playerPos = transform.position;
        Vector3 playerVel = Flat(demo.PlayerVelocity);
        Vector3 fwd = Flat(transform.forward).normalized;
        Vector3 right = Vector3.Cross(Vector3.up, fwd);
        Vector3 baseDesired = wantsStop ? Vector3.zero
                                        : inputDir * Mathf.Max(minBallSpeed, demo.TargetSpeed * (holdTouches ? setupTouchFactor : touchFactor));

        // Simular el balón hacia adelante y revisar cada instante en que esté dentro de la zona de toque:
        // se toca en el primero en que haga falta (no solo cuando entra en la zona).
        float h = Time.fixedDeltaTime / ball.substeps;
        float t = 0f, nextSample = minLeadTime;
        bool firstSample = true;
        while (t < maxLeadTime)
        {
            ball.Integrate(ref s, h);
            t += h;
            if (t < nextSample) continue;
            nextSample += 0.02f;

            bool urgent = firstSample;
            firstSample = false;

            if (s.position.y - ball.groundHeight - ball.radius > maxBallHeight) continue;
            Vector3 rel = Flat(s.position - (playerPos + playerVel * t));
            float ahead = Vector3.Dot(rel, fwd), lateral = Vector3.Dot(rel, right);
            float near = urgent ? urgentNear : zoneNear;
            if (ahead < near || ahead > zoneFar || Mathf.Abs(lateral) > zoneHalfWidth) continue;

            // Pie: el del lado del balón; si va centrado, el preferido
            // Al perfilarse para tirar, el balón se lleva hacia el pie que va a golpear
            Foot f = holdTouches ? setupFoot
                   : lateral > 0.06f ? Foot.Derecho : lateral < -0.06f ? Foot.Izquierdo : preferredFoot;

            // Carril: además de la dirección pedida, cada toque devuelve el balón delante del pie que conduce
            Vector3 desired = baseDesired;
            if (!wantsStop)
            {
                float laneTarget = (f == Foot.Derecho ? 1f : -1f) * (holdTouches ? setupLaneOffset : laneOffset);
                float correction = Mathf.Clamp((laneTarget - lateral) / laneSettleTime, -1.5f, 1.5f);
                desired += right * correction;
            }

            if (!NeedsTouch(s.velocity, desired, wantsStop) && !(urgent && ahead < zoneNear)) continue;
            BuildPlan(s, t, now, desired, wantsStop, f, fwd);
            return;
        }
    }

    /// <summary>
    /// Posesión: el balón está cerca, delante y a ras de suelo. En modo planificado, durante la posesión
    /// los pies y espinillas no chocan físicamente (los toques los decide el controlador).
    /// </summary>
    void UpdatePossession()
    {
        BallPhysics.State s = ball.CurrentState;
        Vector3 rel = Flat(s.position - transform.position);
        float height = s.position.y - ball.groundHeight - ball.radius;
        // Aunque la conducción esté desactivada [I], el jugador no patea el balón sin querer al acercarse
        inPossession = rel.magnitude < possessionRadius
                       && Vector3.Dot(rel, Flat(transform.forward)) > -0.2f
                       && height < maxBallHeight;

        bool disable = mode == ContactMode.Planificado && (touching || (avoidAccidentalContacts && inPossession));
        SetLegColliders(Foot.Derecho, !disable);
        SetLegColliders(Foot.Izquierdo, !disable);
    }

    bool NeedsTouch(Vector3 ballVelocity, Vector3 desired, bool stop)
    {
        Vector3 v = Flat(ballVelocity);
        if (stop) return v.magnitude > 0.4f;
        if (v.magnitude < 0.3f) return true;
        float along = Vector3.Dot(v, desired.normalized);
        return Vector3.Angle(v, desired) > directionTolerance || along < desired.magnitude * 0.8f;
    }

    bool BuildPlan(BallPhysics.State s, float leadTime, float now, Vector3 desired, bool stop, Foot chosenFoot, Vector3 fwd)
    {
        if ((desired - Flat(s.velocity)).magnitude < 0.25f) return false;

        foot = chosenFoot;
        measuring = false;   // un toque nuevo reemplaza la medición pendiente del anterior
        BallSurface fs = foot == Foot.Derecho ? rightFoot : leftFoot;

        // Superficie: empujar hacia el lado del otro pie = interior; hacia afuera = exterior; recto = empeine
        float e = stop ? cushionRestitution : fs.restitution;
        float M = Mathf.Max(0.1f, fs.effectiveMass);
        Vector3 u = SolveTouch(s, desired, M, e, fs.friction, out Vector3 n);   // n = dirección del empuje

        float turn = Vector3.SignedAngle(fwd, n, Vector3.up);          // + derecha, − izquierda
        float inward = foot == Foot.Derecho ? -turn : turn;
        surface = stop ? (inward >= 0f ? FootSurface.Interior : FootSurface.Exterior)
                : inward > 20f ? FootSurface.Interior
                : inward < -20f ? FootSurface.Exterior
                : FootSurface.Empeine;

        footVelocity = Flat(u);   // gesto visual del pie: componente horizontal (el impulso usa la velocidad completa)

        // Pose del pie en el instante de contacto
        Vector3 contact = s.position - n * ball.radius;
        footRotation = FootRotation(surface, foot, n, fwd);
        ankleAtContact = contact - footRotation * SurfacePoint(surface, foot);

        float swing = Mathf.Clamp(backswing / Mathf.Max(footVelocity.magnitude, 0.5f), 0.06f, Mathf.Max(0.06f, leadTime - 0.06f));
        swingStart = ankleAtContact - footVelocity * swing + Vector3.up * 0.03f;

        Transform ankle = animator.GetBoneTransform(foot == Foot.Derecho ? HumanBodyBones.RightFoot : HumanBodyBones.LeftFoot);
        startLocal = transform.InverseTransformPoint(ankle.position);

        tStart = now;
        tContact = now + leadTime;
        tSwing = tContact - swing;
        tEnd = tContact + followThroughTime;
        desiredVelocity = desired;
        cushion = stop;
        touching = true;
        struck = false;

        report = new TouchReport
        {
            valid = true,
            description = $"{FootName(foot)} · {SurfaceName(surface)}{(stop ? " (parada)" : "")}",
            planned = desired
        };
        return true;
    }

    // ───────────────────────────── 2. Física inversa ─────────────────────────────

    /// <summary>
    /// Velocidad del pie para que el balón termine RODANDO con 'desiredRolling' (horizontal).
    ///  - Empuje limpio: la componente tangencial del pie iguala la de la superficie del balón en el contacto,
    ///    así la fricción no lo desvía ni lo aplasta contra el césped; solo actúa el impulso normal.
    ///  - Compensación del deslizamiento: tras el toque el balón conserva su giro anterior y desliza hasta volver
    ///    a rodar, perdiendo parte de la velocidad. Se simula ese tramo y se ajusta el objetivo inmediato.
    /// </summary>
    Vector3 SolveTouch(BallPhysics.State s, Vector3 desiredRolling, float M, float e, float mu, out Vector3 n)
    {
        Vector3 target = desiredRolling;
        n = Vector3.zero;
        Vector3 u = Vector3.zero;
        for (int k = 0; k < 3; k++)
        {
            Vector3 dv = target - Flat(s.velocity);
            if (dv.sqrMagnitude < 1e-4f) break;
            n = dv.normalized;
            u = SolveImmediate(s, n, target, M, e, mu);
            target += desiredRolling - RollingVelocityAfter(s, n, u, M, e, mu);
        }
        Vector3 finalDv = target - Flat(s.velocity);
        if (finalDv.sqrMagnitude > 1e-4f) n = finalDv.normalized;
        if (n == Vector3.zero) n = Flat(transform.forward).normalized;
        return SolveImmediate(s, n, target, M, e, mu);
    }

    /// <summary>Velocidad del pie para que el balón salga con 'target' justo después del contacto.</summary>
    Vector3 SolveImmediate(BallPhysics.State s, Vector3 n, Vector3 target, float M, float e, float mu)
    {
        Vector3 rc = -ball.radius * n;
        Vector3 contactVel = s.velocity + Vector3.Cross(s.angularVelocity, rc);
        Vector3 tangential = contactVel - Vector3.Dot(contactVel, n) * n;   // el pie acompaña la superficie

        float gain = (1f + e) * M / (M + ball.mass);   // cambio del balón por cada m/s de velocidad relativa
        Vector3 vb = Flat(s.velocity);
        float un = Vector3.Dot(vb, n) + Vector3.Dot(target - vb, n) / gain;
        for (int i = 0; i < 4; i++)
        {
            BallPhysics.State test = s;
            ball.ResolveContact(ref test, n, n * un + tangential, 1f / M, e, mu, 0f);
            un += Vector3.Dot(target - Flat(test.velocity), n) / gain;
        }
        return n * un + tangential;
    }

    /// <summary>Simula el toque y el deslizamiento posterior hasta que el balón vuelve a rodar.</summary>
    Vector3 RollingVelocityAfter(BallPhysics.State s, Vector3 n, Vector3 u, float M, float e, float mu)
    {
        ball.ResolveContact(ref s, n, u, 1f / M, e, mu, 0f);
        float h = Time.fixedDeltaTime / ball.substeps;
        for (float t = 0f; t < 0.8f; t += h)
        {
            ball.Integrate(ref s, h);
            Vector3 slip = Flat(s.velocity + Vector3.Cross(s.angularVelocity, -ball.radius * Vector3.up));
            if (s.grounded && slip.magnitude < 0.05f) break;
        }
        return Flat(s.velocity);
    }

    // ───────────────────────────── Ejecución ─────────────────────────────

    void UpdateTouch(float now)
    {
        if (mode == ContactMode.Planificado && !struck && now >= tContact)
        {
            // Se recalcula con el estado real del balón en este instante
            BallSurface fs = foot == Foot.Derecho ? rightFoot : leftFoot;
            BallPhysics.State s = ball.CurrentState;
            float e = cushion ? cushionRestitution : fs.restitution;
            float M = Mathf.Max(0.1f, fs.effectiveMass);
            Vector3 u = SolveTouch(s, desiredVelocity, M, e, fs.friction, out Vector3 n);

            Vector3 J = ball.Strike(n, u, M, e, fs.friction);
            struck = true;
            report.contacted = J != Vector3.zero;
            if (report.contacted) demo.RegisterTouch(report.description, s.position - n * ball.radius, J, u);
        }
        if (now >= tEnd) EndTouch();
    }

    void EndTouch()
    {
        touching = false;
        lastEnd = Time.fixedTime;
        measuring = true;
    }

    /// <summary>El resultado se mide cuando el balón vuelve a rodar (el plan apunta a la velocidad rodando).</summary>
    void MeasureResult(float now)
    {
        BallPhysics.State s = ball.CurrentState;
        Vector3 slip = Flat(s.velocity + Vector3.Cross(s.angularVelocity, -ball.radius * Vector3.up));
        if ((s.grounded && slip.magnitude < 0.05f) || now >= tContact + 0.8f)
        {
            measuring = false;
            report.finished = true;
            report.actual = Flat(s.velocity);
        }
    }

    void OnBallTouched(Collider c, Vector3 point, Vector3 impulse)
    {
        if (!touching || mode != ContactMode.FisicoPuro) return;
        bool mine = foot == Foot.Derecho ? (c == rightFootCol || c == rightShinCol || c == rightInstepCol)
                                         : (c == leftFootCol || c == leftShinCol || c == leftInstepCol);
        if (mine) { report.contacted = true; struck = true; }
    }

    void SetLegColliders(Foot f, bool enabled)
    {
        bool right = f == Foot.Derecho;
        SetEnabled(right ? rightFootCol : leftFootCol, enabled);
        SetEnabled(right ? rightShinCol : leftShinCol, enabled);
        SetEnabled(right ? rightInstepCol : leftInstepCol, enabled);
    }

    static void SetEnabled(Collider c, bool enabled)
    {
        if (c != null && c.enabled != enabled) c.enabled = enabled;
    }

    void OnDisable()
    {
        SetLegColliders(Foot.Derecho, true);
        SetLegColliders(Foot.Izquierdo, true);
    }

    // ───────────────────────────── 3. IK del pie ─────────────────────────────

    void OnAnimatorIK(int layerIndex)
    {
        if (!touching || suspended) return;
        AvatarIKGoal goal = foot == Foot.Derecho ? AvatarIKGoal.RightFoot : AvatarIKGoal.LeftFoot;

        // En modo físico se adelanta un paso: los colliders del cuerpo se leen con un paso de retraso
        float t = Time.fixedTime + (mode == ContactMode.FisicoPuro ? Time.fixedDeltaTime : 0f);
        Vector3 pos;
        float w;
        if (t < tSwing)
        {
            float k = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(tStart, tSwing, t));   // preparación
            pos = Vector3.Lerp(transform.TransformPoint(startLocal), swingStart, k);
            w = k;
        }
        else if (t < tContact)
        {
            pos = Vector3.Lerp(swingStart, ankleAtContact, Mathf.InverseLerp(tSwing, tContact, t));   // golpe
            w = 1f;
        }
        else
        {
            float k = Mathf.InverseLerp(tContact, tEnd, t);                                // acompañamiento
            pos = ankleAtContact + footVelocity * (t - tContact) * (1f - 0.5f * k) + Vector3.up * 0.08f * k;
            w = 1f - Mathf.SmoothStep(0f, 1f, k);
        }

        animator.SetIKPositionWeight(goal, w);
        animator.SetIKRotationWeight(goal, w);
        animator.SetIKPosition(goal, pos);
        animator.SetIKRotation(goal, footRotation);
    }

    /// <summary>
    /// Orientación del pie (marco Humanoid: Z = punta, Y = arriba) para que la normal de la superficie elegida
    /// coincida con n (dirección desde el punto de contacto hacia el centro del balón).
    /// </summary>
    public static Quaternion FootRotation(FootSurface surf, Foot f, Vector3 n, Vector3 fallbackForward)
    {
        Vector3 nh = Flat(n);
        nh = nh.sqrMagnitude > 1e-6f ? nh.normalized : Flat(fallbackForward).normalized;
        bool right = f == Foot.Derecho;
        Quaternion r0;
        switch (surf)
        {
            case FootSurface.Interior:   // cara interna hacia el balón (−X en el pie derecho, +X en el izquierdo)
                r0 = Quaternion.LookRotation(Vector3.Cross(right ? -nh : nh, Vector3.up), Vector3.up); break;
            case FootSurface.Exterior:   // cara externa hacia el balón
                r0 = Quaternion.LookRotation(Vector3.Cross(right ? nh : -nh, Vector3.up), Vector3.up); break;
            default:                     // empeine: punta hacia abajo, cordones de frente
                r0 = Quaternion.LookRotation(nh, Vector3.up) * Quaternion.Euler(50f, 0f, 0f); break;
        }
        // Inclinar lo justo para alinear también la componente vertical de n (golpes por debajo o por encima del centro)
        Vector3 current = r0 * SurfaceNormal(surf, f);
        return Quaternion.FromToRotation(current, n.normalized) * r0;
    }

    /// <summary>Normal hacia afuera de cada superficie, en el marco del pie.</summary>
    public static Vector3 SurfaceNormal(FootSurface surf, Foot f)
    {
        float side = f == Foot.Derecho ? 1f : -1f;
        switch (surf)
        {
            case FootSurface.Interior: return new Vector3(-side, 0f, 0f);
            case FootSurface.Exterior: return new Vector3(side, 0f, 0f);
            default: return Quaternion.Euler(-50f, 0f, 0f) * Vector3.forward;   // cordones
        }
    }

    /// <summary>Punto de la superficie de contacto respecto al tobillo, en el marco del pie.</summary>
    public static Vector3 SurfacePoint(FootSurface surf, Foot f)
    {
        float side = f == Foot.Derecho ? 1f : -1f;
        switch (surf)
        {
            case FootSurface.Interior: return new Vector3(-0.045f * side, -0.035f, 0.06f);
            case FootSurface.Exterior: return new Vector3(0.045f * side, -0.035f, 0.05f);
            default: return new Vector3(0f, 0.02f, 0.08f);
        }
    }

    public static Vector3 Flat(Vector3 v) => new Vector3(v.x, 0f, v.z);
    public static string FootName(Foot f) => f == Foot.Derecho ? "Pie derecho" : "Pie izquierdo";
    public static string SurfaceName(FootSurface s) => s == FootSurface.Interior ? "interior" : s == FootSurface.Exterior ? "exterior" : "empeine";
}
