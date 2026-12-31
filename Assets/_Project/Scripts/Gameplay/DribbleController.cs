using UnityEngine;

/// <summary>
/// Conducción con intención para un personaje Humanoid.
///  1. Decide cuándo: toca si el jugador está por alcanzar el balón o si cambió la dirección pedida. Si puede elegir,
///     lo hace cuando el pie que conduce va hacia adelante en la zancada.
///  2. Decide a dónde: predice dónde estará el jugador tras el toque (PlayerMotor.Predict, giros incluidos) y manda
///     el balón a encontrarse allí con él.
///  3. Física inversa: con el mismo modelo de impulso de BallPhysics despeja la velocidad que debe llevar el pie.
///  4. IK: toca con el pie que en ese momento va adelante en la zancada y corrige su animación lo justo para llegar.
///  5. Al detenerse, pisa el balón con la suela y se queda con él.
/// Si la dirección cambia a mitad de un toque, lo cancela y planifica otro; si al llegar el momento el balón quedó
/// fuera de alcance, el toque falla.
/// Modos de contacto:
///  - Planificado: el impulso se aplica en el instante previsto con el modelo físico (fiable, para jugar).
///  - Físico puro: el impulso lo genera el collider del pie movido por IK (para medir qué tan fiel es la IK).
/// Requiere que la capa del Animator Controller tenga activado "IK Pass" (la herramienta lo activa).
/// </summary>
[RequireComponent(typeof(Animator))]
public partial class DribbleController : MonoBehaviour
{
    public enum Foot { Derecho, Izquierdo }
    public enum FootSurface { Interior, Exterior, Empeine }
    public enum ContactMode { Planificado, FisicoPuro }

    public BallPhysics ball;
    public PlayerMotor motor;
    /// <summary>Toque dado por el controlador: (descripción, punto, impulso, velocidad del pie).</summary>
    public event System.Action<string, Vector3, Vector3, Vector3> TouchApplied;

    [Header("Control")]
    public bool controlEnabled = true;

    [Tooltip("Ajustes de conducción. Vacío = Resources/Ajustes/Conduccion")]
    public DribbleConfig config;
    public DribbleConfig Config => config != null ? config : config = TuningAsset.Load<DribbleConfig>(DribbleConfig.AssetName);

    // Accesos directos a los ajustes (los valores viven en el asset)
    public ContactMode mode { get => Config.mode; set => Config.mode = value; }
    float jogDistance => Config.jogDistance;
    float sprintDistance => Config.sprintDistance;
    float jogInterval => Config.jogInterval;
    float sprintInterval => Config.sprintInterval;
    float turnInterval => Config.turnInterval;
    float maxBallChange => Config.maxBallChange;
    float jogError => Config.jogError;
    float sprintError => Config.sprintError;
    float cooldown => Config.cooldown;
    float directionTolerance => Config.directionTolerance;
    float turnLeadTime => Config.turnLeadTime;
    public bool avoidAccidentalContacts { get => Config.avoidAccidentalContacts; set => Config.avoidAccidentalContacts = value; }
    float possessionRadius => Config.possessionRadius;
    public Foot preferredFoot { get => Config.preferredFoot; set => Config.preferredFoot = value; }
    float laneOffset => Config.laneOffset;
    float zoneNear => Config.zoneNear;
    float zoneFar => Config.zoneFar;
    float zoneHalfWidth => Config.zoneHalfWidth;
    float maxBallHeight => Config.maxBallHeight;
    float reach => Config.reach;
    float minLeadTime => Config.minLeadTime;
    float maxLeadTime => Config.maxLeadTime;
    float trapSpeed => Config.trapSpeed;
    float trapDistance => Config.trapDistance;
    float trapHold => Config.trapHold;
    float maxFootCorrection => Config.maxFootCorrection;
    float backswing => Config.backswing;
    float followThroughTime => Config.followThroughTime;
    float cushionRestitution => Config.cushionRestitution;
    float setupLaneOffset => Config.setupLaneOffset;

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
    /// <summary>Preparando un pase o un tiro: toques cortos también en sprint.</summary>
    [System.NonSerialized] public bool closeControl;
    /// <summary>Pie con el que se va a tirar (lo fija el ShotController al empezar a cargar).</summary>
    [System.NonSerialized] public Foot setupFoot = Foot.Derecho;

    public bool InPossession => inPossession;

    Animator animator;
    BallSurface rightFoot, leftFoot;
    Collider rightFootCol, rightShinCol, rightInstepCol, leftFootCol, leftShinCol, leftInstepCol;

    bool touching, struck, cushion, turning;
    Foot foot = Foot.Derecho;
    FootSurface surface;
    float tStart, tSwing, tContact, tEnd, lastEnd = -10f;
    Vector3 footVelocity, ankleAtContact, swingStart, startLocal;
    Quaternion footRotation;
    TouchReport report;
    bool inPossession, measuring;
    bool trapping, trapContact, pulling;
    float changedSince = -1f;   // desde cuándo está pendiente tocar el balón para lo que se pide ahora
    Vector3 lastInput;
    float trapStart, stillSince;

    // Corrección de cada pie sobre su animación, relativa al cuerpo. Cambia a velocidad limitada: aunque el toque se
    // cancele o cambie de pie, nunca hay un salto de un frame a otro.
    struct FootGoal { public Vector3 offset; public float rotationWeight; public Quaternion rotation; }
    FootGoal rightGoal, leftGoal;
    const float MaxCorrectionSpeed = 7f, ReleaseSpeed = 4f;

    bool missed;                 // el último toque planificado no llegó: sigue pendiente
    bool owned;                  // el último toque fue nuestro y el balón sigue cerca
    Vector3 servedDirection;     // dirección pedida cuando se dio (o planificó) el último toque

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
        if (ball == null || motor == null || rightFoot == null || leftFoot == null) return;
        float now = Time.fixedTime;
        if (suspended)
        {
            if (touching) { touching = false; lastEnd = now; }
            measuring = false;
            inPossession = owned = missed = trapping = kicking = false;
            return;   // qué pierna puede tocar el balón lo decide el tiro
        }
        UpdatePossession();
        if (measuring) MeasureResult(now);
        if (owned && ball.LastTouch != null && ball.LastTouch != transform) owned = missed = false;   // lo tocó otro
        bool kickNow = UpdateKickRequest(now);
        if (kickNow) trapping = false;
        if (trapping) { UpdateTrap(now); return; }
        if (!kickPending && CanTrap()) { StartTrap(now); return; }
        bool changed = kickNow || (!(touching && kicking) && IntentChanged());
        // Seguro: el balón nunca retiene al jugador más de un momento por cada orden suya
        Vector3 input = motor.InputDirection;
        if ((!changed && !touching) || (input - lastInput).sqrMagnitude > 0.01f) changedSince = -1f;
        lastInput = input;
        if (changed && changedSince < 0f) changedSince = now;
        if (changedSince >= 0f && now - changedSince > 1.2f && !touching)
        {
            owned = missed = changed = false;
            changedSince = -1f;
        }
        if (touching && changed && mode == ContactMode.Planificado)
        {
            // Ya no es lo que pide el jugador: se abandona (o se acorta el acompañamiento) y se planifica otro
            if (struck) EndTouch(); else { touching = false; report.valid = false; }
            lastEnd = now - cooldown;
        }
        if (!kickPending) StayWithBall();
        // Un balón que llega se espera aunque ya se pida dirección: esa dirección es la del primer toque
        receiving = !owned && !(touching && struck) && now - kickedAt > 0.3f && ReceiveIncoming();
        if (touching)
        {
            if (kicking && kickHeading.sqrMagnitude > 0.01f) RunThroughKick();
            // La pierna no se arma hasta que el golpe está cerca: si el balón va lejos, primero lo alcanza corriendo
            if (kickClipPending && tContact - now <= KickClipLead)
            {
                kickClipPending = false;
                clipKick = motor.PlayKick(foot == Foot.Derecho, tContact - now, kickNormal, kick.power);
            }
            UpdateTouch(now);
            return;
        }
        if (!controlEnabled || (!changed && now - lastEnd < cooldown)) return;
        if (!kickPending && now - kickedAt < 0.6f && ball.LastTouch == transform) return;   // acaba de soltarlo: que se vaya
        if (TryPlan(now, changed)) return;
        if (owned) GuideToBall(changed);
        else if (!receiving) SeekLooseBall();
    }

    // ───────────────────────────── 1. Planificación ─────────────────────────────

    bool IntentChanged()
    {
        // Esperando un pase: si cambia la dirección pedida, el primer toque se vuelve a preparar mientras haya tiempo
        if (!owned) return touching && !struck && tContact - Time.fixedTime > turnLeadTime && InputChanged();
        if (missed && !touching) return true;
        return InputChanged();
    }

    bool InputChanged()
    {
        Vector3 input = motor.InputDirection;
        bool stopNow = input.sqrMagnitude < 0.01f, stopBefore = servedDirection.sqrMagnitude < 0.01f;
        if (stopNow || stopBefore) return stopNow != stopBefore;
        return Vector3.Angle(input, servedDirection) > directionTolerance;
    }

    /// <summary>A qué distancia deja el balón cada toque. Mientras se prepara un pase o un tiro lo lleva corto, para que el
    /// golpe salga en cuanto se pide.</summary>
    float TouchDistance => closeControl ? jogDistance : Mathf.Lerp(jogDistance, sprintDistance, SprintAmount);

    float SprintAmount => Mathf.InverseLerp(5f, 8f, motor.TargetSpeed);

    /// <summary>Recorre los próximos instantes con las trayectorias previstas del balón y del jugador y planifica el
    /// toque en el primero que sirva.</summary>
    bool TryPlan(float now, bool changed)
    {
        if (!kickPending || motor.Velocity.magnitude < 1.5f) return TryPlan(now, changed, kickPending ? KickLead : 0f, maxLeadTime);
        // Pase en carrera: lo normal es armar la pierna; si para entonces ya habría pasado de largo, lo da en corto
        return TryPlan(now, changed, RunKickLead, maxLeadTime) || TryPlan(now, changed, QuickKickLead, RunKickLead);
    }

    bool TryPlan(float now, bool changed, float kickLead, float latest)
    {
        BallPhysics.State s = ball.CurrentState;
        Vector3 input = motor.InputDirection;
        bool stopped = input.sqrMagnitude < 0.01f, stop = stopped && !kickPending;
        if (stop && Flat(s.velocity).magnitude < 0.4f) { servedDirection = Vector3.zero; return false; }   // ya está controlado

        bool standing = motor.Velocity.magnitude < 2.5f;   // casi parado puede pisarla hacia cualquier lado, también hacia atrás
        float distance = TouchDistance;
        bool incoming = IsIncoming(s);                      // viene hacia él: se controla en cuanto llega al pie
        float maxHeight = owned ? maxBallHeight : 0.45f;    // un balón que bota se puede bajar con el pie
        float first = kickPending ? kickLead : changed || incoming ? turnLeadTime : minLeadTime;
        float h = Time.fixedDeltaTime / ball.substeps, t = 0f;

        // Si hay prisa y ningún pie llega a tiempo en buena posición, se usa el primer instante posible
        bool hasFallback = false;
        BallPhysics.State fallback = s;
        float fallbackTime = 0f;
        Vector3 fallbackForward = Vector3.forward;
        Foot fallbackFoot = preferredFoot, wideFoot = preferredFoot;
        bool hasWide = false;
        BallPhysics.State wide = s;
        float wideTime = 0f;
        Vector3 wideForward = Vector3.forward;

        Vector3 heading = receiving ? Vector3.zero : motor.InputDirection * motor.TargetSpeed;
        if (kickPending)   // soltar la dirección al pasar no lo frena antes de golpear
        {
            if (!receiving && stopped && motor.Velocity.magnitude > 1.5f) heading = motor.Velocity;
            kickHeading = heading;
        }
        PlayerMotor.Body p = motor.Predict(first, heading);
        for (float sample = first; sample <= latest; sample += 0.02f)
        {
            if (sample > first) motor.Advance(ref p, 0.02f, heading);
            if (hasFallback && sample > fallbackTime + (kickPending ? 0.1f : 0.2f)) break;
            for (; t < sample; t += h) ball.Integrate(ref s, h);
            if (s.position.y - ball.groundHeight - ball.radius > maxHeight) continue;

            Vector3 fwd = p.Facing, right = Vector3.Cross(Vector3.up, fwd);
            Vector3 rel = Flat(s.position - p.position);
            float ahead = Vector3.Dot(rel, fwd), lateral = Vector3.Dot(rel, right);

            bool urgent = changed || stop || incoming || (ahead < zoneNear && ahead > -0.3f);   // cambio de intención, o casi lo pisa
            if (urgent) { if (rel.magnitude > reach || (ahead < -0.2f && !standing)) continue; }
            else if (ahead < zoneNear || ahead > Mathf.Min(zoneFar, distance + 0.03f) || Mathf.Abs(lateral) > zoneHalfWidth) continue;

            // Un balón que llega se espera hasta tenerlo cómodo; más lejos solo si ya no va a acercarse más
            if (incoming && rel.magnitude > ComfortReach)
            {
                if (!hasWide) { hasWide = true; wide = s; wideTime = sample; wideForward = fwd; StrideFoot(sample, lateral, true, out wideFoot); }
                continue;
            }

            // El pie lo decide la zancada, no el lado: es el que en ese instante va adelante
            bool natural = StrideFoot(sample, lateral, urgent, out Foot f);
            if (holdTouches) { natural &= f == setupFoot; f = setupFoot; }
            bool sidePass = SideFoot(fwd, out Foot side) && kickPending && motor.Velocity.magnitude > 1.5f;
            if (sidePass) { natural &= f == side; f = side; }
            float outward = f == Foot.Derecho ? lateral : -lateral;
            natural &= outward > -0.3f;                                             // sin cruzar demasiado las piernas
            if (natural && (urgent || sidePass || holdTouches || f == preferredFoot || outward > 0.2f))
            {
                BuildPlan(s, sample, now, stop, f, fwd);
                return true;
            }
            if (urgent && !hasFallback)
            {
                hasFallback = true;
                fallback = s; fallbackTime = sample; fallbackForward = fwd; fallbackFoot = f;
            }
        }
        if (!hasFallback && hasWide && wideTime <= first + 0.03f)
        {
            hasFallback = true;
            fallback = wide; fallbackTime = wideTime; fallbackForward = wideForward; fallbackFoot = wideFoot;
        }
        if (!hasFallback) return false;
        BuildPlan(fallback, fallbackTime, now, stop, fallbackFoot, fallbackForward);
        return true;
    }

    // Fase de la zancada en la que cada tobillo está más adelantado, medida en los clips de trote y carrera
    const float LeftForwardPhase = 0.2f, RightForwardPhase = 0.7f;

    /// <summary>Pie que estará adelante dentro de 'time' segundos. Devuelve si además está en buena posición para tocar.</summary>
    bool StrideFoot(float time, float lateral, bool urgent, out Foot f)
    {
        if (!motor.TryGetStride(time, out float phase))   // parado o arrancando: el del lado del balón
        {
            f = lateral > 0.06f ? Foot.Derecho : lateral < -0.06f ? Foot.Izquierdo : preferredFoot;
            return true;
        }
        float left = Mathf.Abs(Mathf.DeltaAngle(phase * 360f, LeftForwardPhase * 360f)) / 360f;
        float right = Mathf.Abs(Mathf.DeltaAngle(phase * 360f, RightForwardPhase * 360f)) / 360f;
        f = right <= left ? Foot.Derecho : Foot.Izquierdo;
        return Mathf.Min(left, right) < (urgent ? 0.13f : 0.09f);
    }

    const float PullInterval = 0.3f, MaxPull = 6f;

    /// <summary>Dónde se reencontrarán el balón y el jugador, y dentro de cuánto, si se toca dentro de 'lead' segundos.</summary>
    Vector3 MeetingPoint(float lead, bool stop, Foot f, out float interval)
    {
        interval = pulling ? PullInterval : turning || stop ? turnInterval : Mathf.Lerp(jogInterval, sprintInterval, SprintAmount);
        if (pulling)   // el jugador espera a que el balón lo adelante: basta con dejarlo delante de él
            return transform.position + motor.InputDirection * 0.8f
                 + Vector3.Cross(Vector3.up, motor.InputDirection) * (preferredFoot == Foot.Derecho ? laneOffset : -laneOffset);
        PlayerMotor.Body p = motor.Predict(lead, receiving ? Vector3.zero : motor.InputDirection * motor.TargetSpeed);
        motor.Advance(ref p, interval);
        Vector3 fwd = stop ? p.Facing : motor.InputDirection, right = Vector3.Cross(Vector3.up, fwd);
        float lane = holdTouches ? (setupFoot == Foot.Derecho ? setupLaneOffset : -setupLaneOffset)
                                 : (preferredFoot == Foot.Derecho ? laneOffset : -laneOffset);
        return p.position + fwd * TouchDistance + right * lane;
    }

    // ───────────────────────────── Parar con la suela ─────────────────────────────

    /// <summary>Se está deteniendo, ya va despacio y tiene el balón delante, a mano.</summary>
    bool CanTrap()
    {
        if (touching && !(struck && cushion)) return false;   // tras amortiguar, el mismo gesto continúa pisando el balón
        if (!owned || !controlEnabled || holdTouches || mode != ContactMode.Planificado) return false;
        if (motor.InputDirection.sqrMagnitude > 0.01f || motor.Velocity.magnitude > trapSpeed) return false;
        BallPhysics.State s = ball.CurrentState;
        float speed = Flat(s.velocity).magnitude;
        if (speed > 4.5f || (speed < 0.1f && motor.Velocity.magnitude < 0.1f)) return false;
        Vector3 rel = Flat(s.position - transform.position), fwd = motor.Facing;
        float ahead = Vector3.Dot(rel, fwd), lateral = Vector3.Dot(rel, Vector3.Cross(Vector3.up, fwd));
        return ahead > 0.15f && ahead < reach && Mathf.Abs(lateral) < 0.35f && s.position.y - ball.groundHeight - ball.radius < 0.05f;
    }

    void StartTrap(float now)
    {
        trapping = true;
        touching = false;
        trapContact = false;
        trapStart = now;
        stillSince = -1f;
        measuring = missed = false;
        servedDirection = Vector3.zero;
        // En la frenada apoya el izquierdo delante: el libre es el derecho, salvo que el balón quede muy a la izquierda
        Vector3 rel = Flat(ball.CurrentState.position - transform.position);
        foot = Vector3.Dot(rel, Vector3.Cross(Vector3.up, motor.Facing)) > -0.15f ? Foot.Derecho : Foot.Izquierdo;
    }

    void UpdateTrap(float now)
    {
        BallPhysics.State s = ball.CurrentState;
        Vector3 fwd = motor.Facing, right = Vector3.Cross(Vector3.up, fwd);
        Vector3 rel = Flat(s.position - transform.position);
        if (motor.InputDirection.sqrMagnitude > 0.01f || rel.magnitude > reach + 0.15f || s.position.y - ball.groundHeight - ball.radius > 0.1f)
        {
            trapping = false;   // sale jugando, o se le escapó
            lastEnd = now - cooldown;
            return;
        }
        if (now - trapStart < 0.12f) return;   // el pie sube al balón

        // El balón rueda bajo la suela y acompaña al cuerpo hasta quedar delante de él
        Vector3 spot = transform.position + fwd * trapDistance + right * (foot == Foot.Derecho ? 0.1f : -0.1f);
        Vector3 velocity = motor.Velocity + Flat(spot - s.position) * 6f;
        Vector3 J = ball.RollUnderFoot(velocity, 40f * Time.fixedDeltaTime, transform);
        if (!trapContact)
        {
            trapContact = true;
            report = new TouchReport { valid = true, finished = true, contacted = true, description = $"{FootName(foot)} · suela (parada)" };
            TouchApplied?.Invoke(report.description, s.position + Vector3.up * ball.radius, J, Vector3.zero);
        }
        bool still = motor.Velocity.magnitude < 0.05f && Flat(ball.CurrentState.velocity).magnitude < 0.15f;
        if (!still) stillSince = -1f;
        else if (stillSince < 0f) stillSince = now;
        else if (now - stillSince > trapHold) { trapping = false; lastEnd = now; }
    }

    /// <summary>
    /// El jugador no corre más que su balón: si lo lleva a la espalda (acaba de darse la vuelta y el balón viene hacia
    /// el lado pedido), sale despacio hasta que lo adelanta. Si quedó atrás y no viene, hace falta otro toque.
    /// </summary>
    void StayWithBall()
    {
        if (!owned || motor.movementOverride || motor.InputDirection.sqrMagnitude < 0.01f) return;
        if (servedDirection.sqrMagnitude < 0.01f || Vector3.Angle(motor.InputDirection, servedDirection) > directionTolerance) return;
        if (touching && !struck && !turning) return;
        BallPhysics.State s = ball.CurrentState;
        Vector3 rel = Flat(s.position - transform.position), input = motor.InputDirection;
        float along = Vector3.Dot(rel, input), coming = Vector3.Dot(Flat(s.velocity), input);
        if (along > 0.25f) return;
        if (touching && !struck) { motor.Guide(input * Mathf.Min(motor.TargetSpeed, 1.5f)); return; }   // aún no lo ha arrastrado
        if (coming > 1f && rel.magnitude < 2f)
        {
            float pass = coming - (0.4f - along) / 0.25f;   // velocidad con la que el balón lo adelanta en un cuarto de segundo
            motor.Guide(input * Mathf.Min(motor.TargetSpeed, Mathf.Max(pass, 0.6f)));
        }
        else if (!touching) missed = true;
    }

    /// <summary>Balón suelto cerca y más o menos hacia donde corre: lo encara en vez de pasar de largo.</summary>
    void SeekLooseBall()
    {
        if (motor.movementOverride || motor.InputDirection.sqrMagnitude < 0.01f) return;
        BallPhysics.State s = ball.CurrentState;
        if (s.position.y - ball.groundHeight - ball.radius > 0.5f) return;
        Vector3 rel = Flat(s.position - transform.position);
        float distance = rel.magnitude;
        if (distance > 3.5f || distance < 0.2f) return;
        Vector3 v = Flat(s.velocity);
        if (Vector3.Dot(v, rel) > 0f && v.magnitude > motor.TargetSpeed) return;   // se escapa más rápido de lo que corre
        float t = distance / Mathf.Max(1f, motor.TargetSpeed);
        Vector3 there = Flat(s.position + v * t - transform.position);
        if (Vector3.Angle(there, motor.InputDirection) < 50f) motor.Guide(there.normalized * motor.TargetSpeed);
    }

    /// <summary>Con el balón en su poder pero lejos del pie, el jugador corre a alcanzarlo antes de seguir su camino.</summary>
    void GuideToBall(bool changed)
    {
        if (motor.movementOverride) return;
        BallPhysics.State s = ball.CurrentState;
        Vector3 rel = Flat(s.position - transform.position);
        bool stop = motor.InputDirection.sqrMagnitude < 0.01f;
        if (stop && !kickPending && Flat(s.velocity).magnitude < 0.4f) return;
        if (!changed && !stop && Vector3.Dot(rel, motor.Facing) > 0f && Mathf.Abs(Vector3.Dot(rel, Vector3.Cross(Vector3.up, motor.InputDirection))) < zoneHalfWidth * 0.6f
            && rel.magnitude < 1.2f) return;   // va bien encaminado

        // Punto de encuentro: el primero al que llega corriendo a tope (recuperar el balón es siempre un esfuerzo máximo)
        float top = motor.Config.sprintSpeed + 0.5f;
        Vector3 v = Flat(s.velocity);
        Vector3 there = Vector3.zero;
        float speed = 0f;
        for (int i = 1; i <= 24; i++)
        {
            float t = i * 0.05f;
            there = Flat(s.position + v * t - transform.position);
            speed = Mathf.Max(0f, there.magnitude - 0.6f) / t;
            if (speed <= top) break;
        }
        if (speed > 0.5f) motor.Guide(there.normalized * Mathf.Min(speed, top));   // si ya está al lado, manda el jugador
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
        if (rel.magnitude > 4f || height > 0.6f) owned = missed = false;
        inPossession = rel.magnitude < possessionRadius
                       && (owned || Vector3.Dot(rel, Flat(transform.forward)) > -0.2f)   // al pivotar con el balón pasa junto a las piernas
                       && height < maxBallHeight;

        // Un balón manso a sus pies es suyo aunque todavía no lo haya tocado
        if (!owned && inPossession && rel.magnitude < reach && Flat(s.velocity).magnitude < 1f && Time.fixedTime - kickedAt > 0.6f)
        {
            owned = true;
            servedDirection = Vector3.zero;
            if (ball.LastTouch != transform) ball.Claim(transform);
        }

        bool disable = mode == ContactMode.Planificado && (touching || trapping || (avoidAccidentalContacts && inPossession));
        SetLegColliders(Foot.Derecho, !disable);
        SetLegColliders(Foot.Izquierdo, !disable);
    }

    void BuildPlan(BallPhysics.State s, float leadTime, float now, bool stop, Foot chosenFoot, Vector3 fwd)
    {
        foot = chosenFoot;
        kicking = kickPending;
        measuring = false;   // un toque nuevo reemplaza la medición pendiente del anterior
        cushion = stop;
        turning = stop || Vector3.Angle(motor.InputDirection, Flat(s.velocity)) > 25f;
        servedDirection = motor.InputDirection;
        // Balón delante y salida hacia atrás casi parado: lo arrastra con la suela en vez de golpearlo
        Vector3 toBall = Flat(ball.CurrentState.position - transform.position);
        pulling = !kicking && !stop && motor.Velocity.magnitude < 2.5f && Vector3.Dot(toBall.normalized, motor.InputDirection) < -0.3f;
        BallSurface fs = foot == Foot.Derecho ? rightFoot : leftFoot;

        // Superficie: empujar hacia el lado del otro pie = interior; hacia afuera = exterior; recto = empeine
        float e = stop ? cushionRestitution : fs.restitution;
        float M = Mathf.Max(0.1f, fs.effectiveMass);
        Vector3 n, u;   // n = dirección del empuje; u = velocidad del pie
        if (kicking) u = SolveKick(s, leadTime, M, e, fs.friction, out n);
        else
        {
            Vector3 meet = MeetingPoint(leadTime, stop, foot, out float interval);
            u = SolveTouch(s, meet, interval, M, e, fs.friction, out n);
        }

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
        if (pulling) SolePose(s.position, motor.Facing, out ankleAtContact, out footRotation);

        float swing = Mathf.Clamp(backswing / Mathf.Max(footVelocity.magnitude, 0.5f), 0.04f, Mathf.Max(0.04f, leadTime - 0.06f));
        swingStart = ankleAtContact - footVelocity * swing + Vector3.up * 0.03f;

        Transform ankle = animator.GetBoneTransform(foot == Foot.Derecho ? HumanBodyBones.RightFoot : HumanBodyBones.LeftFoot);
        startLocal = transform.InverseTransformPoint(ankle.position);

        tStart = now;
        tContact = now + leadTime;
        tSwing = tContact - swing;
        tEnd = tContact + (kicking ? 0.25f : followThroughTime);
        clipKick = false;
        kickClipPending = kicking;
        kickNormal = n;
        touching = true;
        struck = false;

        report = new TouchReport
        {
            valid = true,
            description = $"{FootName(foot)} · {(pulling ? "suela" : SurfaceName(surface))}{(kicking ? " (pase)" : stop ? " (parada)" : turning ? " (giro)" : "")}",
            planned = RollingVelocityAfter(s, n, u, M, e, fs.friction)
        };
    }

    // ───────────────────────────── 2. Física inversa ─────────────────────────────

    /// <summary>
    /// Velocidad del pie para que el balón esté en 'meet' al cabo de 'interval' segundos.
    /// Tras un toque el balón desliza y luego rueda, y en ese tramo cambia mucho de velocidad: en vez de aproximarlo,
    /// se simula el recorrido completo y se corrige el golpe hasta que llega.
    ///  - Empuje limpio: el pie acompaña la superficie del balón, así la fricción no lo desvía ni lo aplasta.
    /// </summary>
    Vector3 SolveTouch(BallPhysics.State s, Vector3 meet, float interval, float M, float e, float mu, out Vector3 n)
    {
        Vector3 v0 = Flat(s.velocity), change = Flat(meet - s.position) / interval - v0;
        n = Vector3.zero;
        Vector3 u = Vector3.zero;
        for (int k = 0; k < 6; k++)
        {
            change = Vector3.ClampMagnitude(change, pulling ? MaxPull : maxBallChange);
            n = change.sqrMagnitude > 1e-4f ? change.normalized : Flat(transform.forward).normalized;
            u = SolveImmediate(s, n, v0 + change, M, e, mu);
            Vector3 miss = Flat(meet - PositionAfter(s, n, u, M, e, mu, interval));
            if (k == 5 || miss.sqrMagnitude < 0.0004f) break;
            change += miss / interval;
        }
        return u;
    }

    Vector3 PositionAfter(BallPhysics.State s, Vector3 n, Vector3 u, float M, float e, float mu, float time)
    {
        ball.ResolveContact(ref s, n, u, 1f / M, e, mu, 0f);
        const float h = 0.0025f;
        for (float t = 0f; t < time; t += h) ball.Integrate(ref s, h);
        return s.position;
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
            // Se recalcula con el estado real del balón y del jugador en este instante
            struck = true;
            BallSurface fs = foot == Foot.Derecho ? rightFoot : leftFoot;
            BallPhysics.State s = ball.CurrentState;
            bool reachable = Flat(s.position - transform.position).magnitude <= reach + 0.1f
                             && s.position.y - ball.groundHeight - ball.radius <= (owned ? maxBallHeight : 0.5f);
            if (!reachable) { missed = true; EndTouch(); return; }   // no llegó: el balón sigue su camino
            missed = false;
            if (kicking) { StrikeKick(s, fs, now); return; }
            if (!owned)   // control: vale lo que pida en el instante de tocarlo
            {
                servedDirection = motor.InputDirection;
                cushion = servedDirection.sqrMagnitude < 0.01f;
            }

            Vector3 meet = MeetingPoint(0f, cushion, foot, out float interval);
            float e = cushion ? cushionRestitution : fs.restitution;
            float M = Mathf.Max(0.1f, fs.effectiveMass);
            Vector3 u = SolveTouch(s, meet, interval, M, e, fs.friction, out Vector3 n);

            report.planned = RollingVelocityAfter(s, n, u, M, e, fs.friction);

            // Error humano en el gesto del pie, nunca en el balón
            float sigma = Mathf.Lerp(jogError, sprintError, SprintAmount);
            if (!owned) sigma += PassSettings.receiveError * Flat(s.velocity - motor.Velocity).magnitude;   // controlar un balón rápido cuesta más
            Quaternion error = Quaternion.AngleAxis(Gauss() * sigma, Vector3.up);
            n = error * n;
            u = error * u;

            Vector3 J = ball.Strike(n, u, M, e, fs.friction, transform);
            report.contacted = J != Vector3.zero;
            owned |= report.contacted;
            if (report.contacted) changedSince = -1f;
            if (report.contacted) TouchApplied?.Invoke(report.description, s.position - n * ball.radius, J, u);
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
        if (mine) { report.contacted = true; struck = true; owned = true; }
    }

    /// <summary>Durante un tiro: con qué parte de qué pie se puede tocar el balón. null = con ninguna.</summary>
    public void SetShotContact(Foot? foot, bool instep)
    {
        SetLegColliders(Foot.Derecho, false);
        SetLegColliders(Foot.Izquierdo, false);
        if (foot == null) return;
        bool right = foot == Foot.Derecho;
        SetEnabled(instep ? (right ? rightInstepCol : leftInstepCol) : (right ? rightFootCol : leftFootCol), true);
    }

    /// <summary>Terminó el tiro: las piernas vuelven a ser sólidas.</summary>
    public void EndShotContact()
    {
        SetLegColliders(Foot.Derecho, true);
        SetLegColliders(Foot.Izquierdo, true);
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
        if (layerIndex != 0) return;
        if (suspended) { rightGoal = leftGoal = default; return; }   // el tiro mueve los pies
        if (mode == ContactMode.FisicoPuro) { PhysicalSwingIK(); return; }

        float now = Time.fixedTime;
        bool active = touching || trapping;
        Vector3 position = Vector3.zero;
        Quaternion rotation = Quaternion.identity;
        float weight = 0f;
        if (active)
        {
            if (trapping)
            {
                SolePose(ball.CurrentState.position, motor.Facing, out position, out rotation);
                weight = Mathf.SmoothStep(0f, 1f, (now - trapStart) / 0.12f);
            }
            else
            {
                // El objetivo viaja con el cuerpo, así la corrección crece poco a poco sobre la zancada en vez de
                // sustituirla: en el instante del contacto el pie está donde debe
                position = ankleAtContact + motor.Velocity * (now - tContact);
                rotation = footRotation;
                if (kicking && now < tContact)   // armado: el pie va atrás antes de golpear
                {
                    Vector3 swing = footVelocity.normalized;
                    if (clipKick) swing -= motor.Facing * Vector3.Dot(swing, motor.Facing);   // el clip ya arma hacia delante; falta el gesto de lado
                    position -= swing * KickBackswing * Mathf.Sin(Mathf.PI * Mathf.InverseLerp(tStart, tContact, now));
                }
                if (now < tContact) weight = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(tStart, tContact, now));
                else
                {
                    float k = Mathf.InverseLerp(tContact, tEnd, now);
                    position += Vector3.ClampMagnitude(footVelocity - motor.Velocity, kicking ? 4f : 1.5f) * (now - tContact);
                    weight = 1f - Mathf.SmoothStep(0f, 1f, k);
                }
            }
        }
        MoveFoot(Foot.Derecho, active && foot == Foot.Derecho, position, rotation, weight);
        MoveFoot(Foot.Izquierdo, active && foot == Foot.Izquierdo, position, rotation, weight);
    }

    /// <summary>Suela sobre el balón, con la punta algo levantada.</summary>
    void SolePose(Vector3 ballPosition, Vector3 forward, out Vector3 ankle, out Quaternion rotation)
    {
        ankle = ballPosition + Vector3.up * (ball.radius + 0.08f) - forward * 0.05f;
        rotation = Quaternion.LookRotation(forward, Vector3.up) * Quaternion.Euler(-12f, 0f, 0f);
    }

    void MoveFoot(Foot f, bool active, Vector3 position, Quaternion rotation, float weight)
    {
        AvatarIKGoal ik = f == Foot.Derecho ? AvatarIKGoal.RightFoot : AvatarIKGoal.LeftFoot;
        ref FootGoal goal = ref (f == Foot.Derecho ? ref rightGoal : ref leftGoal);
        Vector3 animated = animator.GetIKPosition(ik);
        Quaternion inverse = Quaternion.Inverse(transform.rotation);
        float dt = Time.fixedDeltaTime;

        Vector3 wanted = Vector3.zero;
        if (active)
        {
            wanted = inverse * (position - animated) * weight;
            // Tope: si el pie de la animación está lejos, se acerca lo que puede en lugar de estirarse
            if (!trapping) wanted = Vector3.ClampMagnitude(wanted, kicking ? maxFootCorrection + 0.15f : maxFootCorrection);
            Quaternion local = inverse * rotation;
            goal.rotation = goal.rotationWeight <= 0f ? local : Quaternion.Slerp(goal.rotation, local, 0.25f);
        }
        goal.offset = Vector3.MoveTowards(goal.offset, wanted, (active ? MaxCorrectionSpeed : ReleaseSpeed) * dt);
        goal.rotationWeight = Mathf.MoveTowards(goal.rotationWeight, active ? weight * 0.7f : 0f, dt / 0.1f);
        if (goal.rotationWeight <= 0f && goal.offset.sqrMagnitude < 1e-6f) return;

        animator.SetIKPositionWeight(ik, 1f);
        animator.SetIKPosition(ik, animated + transform.rotation * goal.offset);
        if (goal.rotationWeight <= 0f) return;
        animator.SetIKRotationWeight(ik, goal.rotationWeight);
        animator.SetIKRotation(ik, transform.rotation * goal.rotation);
    }

    /// <summary>Modo físico puro: el pie describe el golpe completo, porque el impulso lo genera su collider.</summary>
    void PhysicalSwingIK()
    {
        if (!touching) return;
        AvatarIKGoal goal = foot == Foot.Derecho ? AvatarIKGoal.RightFoot : AvatarIKGoal.LeftFoot;
        float t = Time.fixedTime + Time.fixedDeltaTime;   // los colliders del cuerpo se leen con un paso de retraso
        Vector3 pos;
        float w;
        if (t < tSwing)
        {
            w = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(tStart, tSwing, t));               // preparación
            pos = Vector3.Lerp(transform.TransformPoint(startLocal), swingStart, w);
        }
        else if (t < tContact)
        {
            pos = Vector3.Lerp(swingStart, ankleAtContact, Mathf.InverseLerp(tSwing, tContact, t));   // golpe
            w = 1f;
        }
        else
        {
            float k = Mathf.InverseLerp(tContact, tEnd, t);                                   // acompañamiento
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

    static float Gauss()
    {
        float u1 = Mathf.Max(1e-6f, 1f - Random.value), u2 = Random.value;
        return Mathf.Sqrt(-2f * Mathf.Log(u1)) * Mathf.Sin(2f * Mathf.PI * u2);
    }

    public static Vector3 Flat(Vector3 v) => new Vector3(v.x, 0f, v.z);
    public static string FootName(Foot f) => f == Foot.Derecho ? "Pie derecho" : "Pie izquierdo";
    public static string SurfaceName(FootSurface s) => s == FootSurface.Interior ? "interior" : s == FootSurface.Exterior ? "exterior" : "empeine";
}
