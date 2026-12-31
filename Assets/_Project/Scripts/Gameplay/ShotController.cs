using System;
using UnityEngine;

/// <summary>
/// Tiro con contacto 100 % físico.
/// Regla: el código decide el GESTO (lo que el jugador intenta), nunca el resultado. El balón solo reacciona al
/// collider del botín según dónde lo golpeó, a qué velocidad y con qué ángulo.
///
///  1. Intención: dirección, potencia (mantener Espacio) y tipo de golpe (1–5, cruceta o el menú). Desde que se pulsa, la
///     dirección solo apunta: el jugador sigue su carrera. Con el arco delante, elige el palo y la potencia la altura.
///  2. Gesto: el tipo define cómo se intenta golpear (superficie del pie, inclinación del contacto, barrido).
///     Se elige el pie, se planifica el instante de contacto con la predicción del balón y se coloca el pie de apoyo.
///  3. Error humano: pequeñas desviaciones en el gesto (dirección del pie, punto de contacto, velocidad, timing)
///     que crecen con la potencia, la pierna menos hábil y la incomodidad.
///  4. Ejecución: IK del pie que golpea y del pie de apoyo; el impulso lo genera el botín (sin ningún ajuste).
///  5. Diagnóstico: dónde intentó golpear vs dónde golpeó, con qué parte del cuerpo, salida del balón y si fue gol.
/// </summary>
[RequireComponent(typeof(Animator))]
public class ShotController : MonoBehaviour
{
    public enum FootSurface { Interior, Exterior, Empeine }

    [Serializable]
    public class ShotType
    {
        public string name = "Tiro";
        public FootSurface surface = FootSurface.Empeine;
        [Tooltip("Velocidad del pie (m/s) con potencia mínima y máxima")] public float minFootSpeed = 12f, maxFootSpeed = 24f;
        [Tooltip("Inclinación hacia arriba de la normal de contacto (°): golpear por debajo del centro eleva el balón")] public float elevation = 10f;
        [Tooltip("Desvío lateral de la normal de contacto (°, pie derecho; + = derecha)")] public float launchSide;
        [Tooltip("Barrido lateral del pie respecto a la normal (°, pie derecho; + = derecha): genera efecto lateral")] public float brushYaw;
        [Tooltip("Barrido vertical del pie respecto a la normal (°; − = el pie va por debajo): genera efecto hacia atrás")] public float brushPitch;
        [Tooltip("Zona del botín que golpea: distancia (m) desde el tobillo hacia la punta")] public float sweetSpot = 0.07f;

        [Header("Postura del cuerpo en el golpe")]
        [Tooltip("Inclinación del tronco (°): + hacia atrás (elevar), − sobre el balón (tiro raso)")] public float torsoPitch;
        [Tooltip("Apertura de cadera (°): + la cadera del pie que golpea va hacia atrás (presentar el interior), − se cierra")] public float hipYaw;
        [Tooltip("Inclinación lateral (°) alejándose del pie que golpea")] public float torsoRoll;

        public ShotType() { }
        public ShotType(string name, FootSurface surface, float vMin, float vMax, float elevation, float side, float yaw, float pitch, float sweet,
                        float torsoPitch, float hipYaw, float torsoRoll)
        {
            this.name = name; this.surface = surface; minFootSpeed = vMin; maxFootSpeed = vMax; this.elevation = elevation;
            launchSide = side; brushYaw = yaw; brushPitch = pitch; sweetSpot = sweet;
            this.torsoPitch = torsoPitch; this.hipYaw = hipYaw; this.torsoRoll = torsoRoll;
        }
    }

    public BallPhysics ball;
    public PlayerMotor motor;
    /// <summary>Entrada humana. Sin ella, el jugador no tira por teclado ni mando.</summary>
    [NonSerialized] public MatchInput controls;
    public DribbleController dribble;

    [Tooltip("Ajustes de tiro. Vacío = Resources/Ajustes/Tiro")]
    public ShotConfig config;
    public ShotConfig Config => config != null ? config : config = TuningAsset.Load<ShotConfig>(ShotConfig.AssetName);

    public int typeIndex = 0;
    public DribbleController.Foot preferredFoot = DribbleController.Foot.Derecho;

    // Accesos directos a los ajustes (los valores viven en el asset)
    ShotType[] types => Config.types;
    float chargeTime => Config.chargeTime;
    float strikeNear => Config.strikeNear;
    float strikeFar => Config.strikeFar;
    float strikeInner => Config.strikeInner;
    float strikeOuter => Config.strikeOuter;
    float minLeadTime => Config.minLeadTime;
    float maxLeadTime => Config.maxLeadTime;
    float bodyBack => Config.bodyBack;
    float bodySide => Config.bodySide;
    bool adjustPosture => Config.adjustPosture;
    float reachFraction => Config.reachFraction;
    float maxLowering => Config.maxLowering;
    float maxBodyShift => Config.maxBodyShift;
    float swingLength => Config.swingLength;
    float straightLength => Config.straightLength;
    float followThroughTime => Config.followThroughTime;
    float plantSide => Config.plantSide;
    float plantBack => Config.plantBack;
    public bool humanError { get => Config.humanError; set => Config.humanError = value; }
    float angleError => Config.angleError;
    float speedError => Config.speedError;
    float timingError => Config.timingError;
    float weakFootFactor => Config.weakFootFactor;
    int shotSubsteps => Config.shotSubsteps;

    // Medidas reglamentarias (iguales a la escena generada)
    const float GoalLineZ = 52.5f, GoalHalfWidth = 3.66f, GoalHeight = 2.44f;

    const float MaxMishit = 0.02f;   // cuánto puede fallar el punto de contacto (m) por llegar antes o después

    enum Phase { Idle, Charging, Executing }
    Phase phase = Phase.Idle;

    Animator animator;
    Collider rightFootCol, leftFootCol;
    CapsuleCollider rightBoot, leftBoot;
    Transform rightInstep, leftInstep;
    Transform rightHip, leftHip;
    float rightLeg = 0.85f, leftLeg = 0.85f;
    Vector3 rightHipLocal = new Vector3(0.09f, -0.06f, 0f), leftHipLocal = new Vector3(-0.09f, -0.06f, 0f);
    BoxCollider rightInstepBox, leftInstepBox;
    float chargeStart, power;
    bool releaseRequested;
    float pressedAt = -1f, releasedAt = -1f, planBefore;
    bool clipPlayed;
    Vector3 bodyFacing, runVelocity;
    int normalSubsteps;

    // Plan del tiro
    DribbleController.Foot kickFoot;
    ShotType shotType;
    Vector3 aim, aimRight, swingDir, ankleAtContact, swingStart, swingCtrl, swingLow, startLocal, plantPos, bodyTarget;
    Quaternion footRotation, plantRotation;
    float footSpeed, tStart, tSwing, tLow, tContact, tEnd, trackUntil;
    bool tracking;

    public struct ShotReport
    {
        public bool valid, contacted, launched, finished;
        public string type, foot, firstPart, outcome;
        public float power, appliedAngleError, appliedSpeedError, appliedTimingError;
        public bool atGoal;
        public Vector3 target;                      // punto del arco que buscaba
        public Vector2 idealOffset, actualOffset;   // punto de contacto sobre el balón visto desde atrás (m)
        public float speed, launchAngle, sideSpin, backSpin;
        public float contactTime;
        public float plannedFootSpeed, measuredFootSpeed, orientationError;
        public float plannedAnkleHeight, actualAnkleHeight, hipLowering, bodyShift;
    }
    ShotReport report;
    public ShotReport LastReport => report;

    Texture2D ballTexture, dotTexture;
    string[] typeNames;

    // ───────────────────────────── Ciclo de vida ─────────────────────────────

    void Awake()
    {
        animator = GetComponent<Animator>();
        foreach (Transform t in GetComponentsInChildren<Transform>(true))
        {
            if (t.name == "Contacto_Pie derecho") { rightFootCol = t.GetComponent<Collider>(); rightBoot = t.GetComponent<CapsuleCollider>(); }
            if (t.name == "Contacto_Pie izquierdo") { leftFootCol = t.GetComponent<Collider>(); leftBoot = t.GetComponent<CapsuleCollider>(); }
            if (t.name == "Contacto_Empeine derecho") { rightInstep = t; rightInstepBox = t.GetComponent<BoxCollider>(); }
            if (t.name == "Contacto_Empeine izquierdo") { leftInstep = t; leftInstepBox = t.GetComponent<BoxCollider>(); }
        }
        if (rightBoot == null || leftBoot == null || rightInstepBox == null || leftInstepBox == null)
            Debug.LogWarning("ShotController: faltan el botín en cápsula o la placa del empeine. Vuelve a ejecutar Fútbol > 4. Configurar jugador animado.", this);

        RaiseInstep(rightInstep, rightInstepBox, rightBoot);
        RaiseInstep(leftInstep, leftInstepBox, leftBoot);

        rightHip = animator.GetBoneTransform(HumanBodyBones.RightUpperLeg);
        leftHip = animator.GetBoneTransform(HumanBodyBones.LeftUpperLeg);
        rightLeg = LegLength(HumanBodyBones.RightUpperLeg, HumanBodyBones.RightLowerLeg, HumanBodyBones.RightFoot, rightLeg);
        leftLeg = LegLength(HumanBodyBones.LeftUpperLeg, HumanBodyBones.LeftLowerLeg, HumanBodyBones.LeftFoot, leftLeg);

        RefreshTypeNames();
        ballTexture = MakeCircleTexture(96);
        dotTexture = MakeDotTexture(14);
    }

    /// <summary>El balón tiene que llegar a los cordones antes que al resto del botín; si la placa queda hundida, golpea
    /// la cápsula y sale mucho más alto de lo que se intenta. La saca lo justo.</summary>
    static void RaiseInstep(Transform plate, BoxCollider box, CapsuleCollider boot)
    {
        const float ballRadius = 0.11f, margin = 0.006f;
        if (plate == null || box == null || boot == null) return;
        float s = boot.transform.lossyScale.x;
        Transform foot = boot.transform;
        Vector3 normal = plate.rotation * Vector3.up, top = plate.TransformPoint(box.center + Vector3.up * box.size.y * 0.5f);
        Vector3 axis = foot.rotation * Vector3.forward, center = foot.position + foot.rotation * (boot.center * s);
        for (int i = 0; i < 40; i++)
        {
            Vector3 toBall = top + normal * ballRadius - center;
            toBall -= axis * Mathf.Clamp(Vector3.Dot(toBall, axis), -boot.height * s * 0.5f + boot.radius * s, boot.height * s * 0.5f - boot.radius * s);
            if (toBall.magnitude >= ballRadius + boot.radius * s + margin) return;
            plate.position += normal * 0.001f;
            top += normal * 0.001f;
        }
    }

    void RefreshTypeNames()
    {
        typeNames = new string[types.Length];
        for (int i = 0; i < types.Length; i++) typeNames[i] = $"{i + 1}. {types[i].name}";
        typeIndex = Mathf.Clamp(typeIndex, 0, Mathf.Max(0, types.Length - 1));
    }

    void Start()
    {
        if (ball != null)
        {
            ball.Touched += OnBallTouched;
            normalSubsteps = ball.substeps;
        }
        if (dribble != null) preferredFoot = dribble.preferredFoot;
    }

    void OnDestroy()
    {
        if (ball != null) { ball.Touched -= OnBallTouched; ball.substeps = Mathf.Max(1, normalSubsteps); }
        if (motor != null) { motor.movementOverride = false; motor.ReleaseCourse(this); }
        if (dribble != null) { dribble.suspended = false; dribble.holdTouches = false; }
    }

    void Update()
    {
        ReadInput();
        if (phase == Phase.Charging && !releaseRequested) power = Mathf.Clamp01((Time.time - chargeStart) / chargeTime);
    }

    void ReadInput()
    {
        MatchInput input = controls;
        if (input == null) return;
        if (input.ShootPressed) { pressedAt = Time.time; releasedAt = -1f; }
        if (input.ShootReleased) releasedAt = Time.time;
        // Memoria del botón: si se pulsó mientras terminaba otro gesto, el tiro empieza en cuanto puede
        bool down = pressedAt >= 0f && Time.time - pressedAt < 0.35f, up = releasedAt >= 0f;
        if (input.ShotTypeKey >= 0 && input.ShotTypeKey < types.Length) typeIndex = input.ShotTypeKey;
        if (input.ShotTypeStep != 0) typeIndex = (typeIndex + input.ShotTypeStep + types.Length) % types.Length;
        if (down && phase == Phase.Idle)
        {
            Press();
            chargeStart = pressedAt;
            pressedAt = -1f;
        }
        if (up && phase == Phase.Charging && !releaseRequested) Release((releasedAt - chargeStart) / chargeTime);
    }

    /// <summary>Empieza a cargar. Desde aquí la dirección apunta y la carrera se mantiene.</summary>
    public void Press()
    {
        if (phase != Phase.Idle) return;
        phase = Phase.Charging; chargeStart = Time.time; power = 0f; tracking = releaseRequested = false;
        if (dribble == null) return;
        dribble.CancelKick();
        dribble.closeControl = true;
        dribble.holdTouches = true;   // al cargar, se perfila
        dribble.setupFoot = preferredFoot;
        if (dribble.Owns) motor.HoldCourse(this, dribble.BallVelocity);
        else if (dribble.ExpectsBall) motor.HoldStill(this);   // de primera
    }

    /// <summary>Tira en cuanto llegue al balón con esa potencia (0–1).</summary>
    public void Release(float strength)
    {
        if (phase != Phase.Charging) return;
        power = Mathf.Clamp01(strength);
        releaseRequested = true;
        planBefore = Time.fixedTime + Config.buffer;
        if (dribble != null) { dribble.holdTouches = false; dribble.closeControl = true; }
    }

    void FixedUpdate()
    {
        if (ball == null || motor == null) return;
        float now = Time.fixedTime;

        if (releaseRequested && phase == Phase.Charging)
        {
            // Hasta que el pie pueda llegar de verdad, sigue conduciendo; si pierde la ocasión, lo olvida
            if (PlanShot(now))
            {
                releaseRequested = false;
                if (dribble != null) dribble.suspended = true;   // a partir de aquí el cuerpo es 100 % físico
            }
            else if (now > planBefore) { releaseRequested = false; EndGesture(); }
        }

        if (phase == Phase.Executing)
        {
            // Más subpasos alrededor del contacto: un botín a 25 m/s recorre ~1 cm por subpaso
            bool precise = now >= tSwing - 0.03f && now <= tContact + 0.12f;
            ball.substeps = precise ? Mathf.Max(normalSubsteps, shotSubsteps) : normalSubsteps;
            if (!clipPlayed && now >= tContact - 0.32f)
            {
                clipPlayed = true;
                motor.PlayShot(kickFoot == DribbleController.Foot.Derecho, tContact - now);
            }
            UpdateBodyPlacement(now);
            // Solo golpea el pie del tiro, con la superficie elegida y durante el golpe: la pierna de apoyo y el resto
            // del gesto pasan junto al balón sin desviarlo
            bool striking = now >= tSwing && now <= tContact + 0.06f && !(report.contacted && now > report.contactTime + 0.02f);
            if (dribble != null) dribble.SetShotContact(striking ? kickFoot : (DribbleController.Foot?)null, shotType.surface == FootSurface.Empeine);
            if (now >= tEnd + 0.2f) EndGesture();
        }

        if (tracking)
        {
            if (report.contacted && !report.launched && now >= report.contactTime + 0.04f) MeasureLaunch();
            if (report.contacted) CheckGoal();
            bool stopped = ball.CurrentState.velocity.sqrMagnitude < 0.01f && now > tEnd + 0.3f;
            if (report.finished || now > trackUntil || stopped) StopTracking();
        }
    }

    /// <summary>El jugador se acomoda junto al balón; tras el contacto, la carrera se le va gastando sola.</summary>
    void UpdateBodyPlacement(float now)
    {
        motor.movementOverride = true;
        motor.overrideFacing = bodyFacing;
        if (now < tContact)
        {
            Vector3 toTarget = Flat(bodyTarget - transform.position);
            float remaining = Mathf.Max(tContact - now, 0.05f);
            motor.overrideVelocity = Vector3.ClampMagnitude(toTarget / remaining, motor.SprintSpeed);
            runVelocity = Flat(motor.Velocity);
        }
        else motor.overrideVelocity = runVelocity * Mathf.Lerp(0.85f, 0.25f, Mathf.InverseLerp(tContact, tEnd + 0.2f, now));
    }

    void EndGesture()
    {
        phase = Phase.Idle;
        ball.substeps = normalSubsteps;
        motor.movementOverride = false;
        motor.ReleaseCourse(this);
        if (dribble != null) { dribble.suspended = dribble.holdTouches = dribble.closeControl = false; dribble.EndShotContact(); }
    }

    void StopTracking()
    {
        tracking = false;
        if (!report.contacted) report.outcome = "El pie no llegó a tocar el balón";
        else if (string.IsNullOrEmpty(report.outcome)) report.outcome = "No llegó a la línea de fondo";
        report.finished = true;
    }

    // ───────────────────────────── Planificación del gesto ─────────────────────────────

    /// <summary>Punto del arco que busca, si lo tiene delante. La dirección elige el palo; sin ella, va hacia donde corre.
    /// La potencia elige la altura, y pasada de fuerza se va por encima.</summary>
    bool FindGoalTarget(Vector3 from, Vector3 fwd, out Vector3 target)
    {
        target = Vector3.zero;
        if (!Config.aimAtGoal) return false;
        Vector3 stick = motor.AimDirection;
        bool pointing = stick.sqrMagnitude > 0.01f;
        for (int side = -1; side <= 1; side += 2)
        {
            Vector3 to = Flat(new Vector3(0f, 0f, side * GoalLineZ) - from);
            if (to.z * side < 1f || to.magnitude > Config.goalAimDistance) continue;
            float body = Vector3.Angle(fwd, to), aimed = pointing ? Vector3.Angle(stick, to) : 0f;
            if (pointing ? !(aimed < 65f || (aimed < 100f && body < 75f)) : body > 75f) continue;

            float limit = GoalHalfWidth - Config.postMargin, x;
            float corner = pointing ? Mathf.Clamp(stick.x / 0.6f, -1f, 1f) : 0f;
            if (Mathf.Abs(corner) > 0.3f) x = corner * limit;
            else x = fwd.z * side > 0.2f ? Mathf.Clamp(from.x + fwd.x / (fwd.z * side) * to.z * side, -limit, limit) : 0f;
            float height = power < Config.safePower ? Mathf.Lerp(Config.lowHeight, Config.safeHeight, power / Config.safePower)
                                                    : Mathf.Lerp(Config.safeHeight, Config.wildHeight, (power - Config.safePower) / Mathf.Max(0.01f, 1f - Config.safePower));
            target = new Vector3(x, ball.groundHeight + height, side * GoalLineZ);
            return true;
        }
        return false;
    }

    /// <summary>Gesto que llevaría el balón al objetivo: imagina el golpe con la misma física y corrige la dirección y la
    /// altura del contacto. Es la intención del jugador; el error humano y el choque real vienen después.</summary>
    void SolveGesture(BallPhysics.State at, Vector3 target, float speed, ref Vector3 n, ref Vector3 sw)
    {
        BallSurface boot = (kickFoot == DribbleController.Foot.Derecho ? rightBoot : leftBoot)?.GetComponent<BallSurface>();
        float e = boot != null ? boot.restitution : 0.5f, mu = boot != null ? boot.friction : 0.55f, inv = boot != null ? boot.InverseMass : 0.5f;
        float yaw = 0f, pitch = 0f, distance = Mathf.Max(1f, Flat(target - at.position).magnitude);
        float lowest = -Mathf.Max(0f, shotType.elevation - 2f), highest = 10f;
        bool lob = shotType.elevation > 25f;   // el picado conserva su altura
        Vector3 n0 = n, sw0 = sw, lift = Vector3.Cross(n, Vector3.up).normalized;
        const float step = 0.0025f;
        for (int i = 0; i < 6; i++)
        {
            Quaternion fix = Quaternion.AngleAxis(yaw, Vector3.up) * Quaternion.AngleAxis(pitch, lift);
            n = fix * n0;
            sw = fix * sw0;
            BallPhysics.State s = at;
            float along = speed + Mathf.Max(0f, Vector3.Dot(at.velocity, sw.normalized));
            ball.ResolveContact(ref s, n, sw.normalized * along, inv, e, mu, 0f);
            float t = 0f, sign = Mathf.Sign(target.z - at.position.z);
            while (t < 2.5f && (target.z - s.position.z) * sign > 0f) { ball.Integrate(ref s, step); t += step; }
            if ((target.z - s.position.z) * sign > 0f && i > 2) break;   // no llega con esa fuerza: que salga como salga
            yaw += Vector3.SignedAngle(Flat(s.position - at.position), Flat(target - at.position), Vector3.up);
            if (!lob) pitch = Mathf.Clamp(pitch + Mathf.Atan2(target.y - s.position.y, distance) * Mathf.Rad2Deg, lowest, highest);
            yaw = Mathf.Clamp(yaw, -45f, 45f);   // de primera, con el balón cruzando fuerte, hay que apuntar bastante al lado
        }
    }

    bool PlanShot(float now)
    {
        shotType = types[Mathf.Clamp(typeIndex, 0, types.Length - 1)];
        Vector3 fwd = motor.InputDirection.sqrMagnitude > 0.01f ? motor.InputDirection : Flat(transform.forward).normalized;
        bool atGoal = FindGoalTarget(Flat(ball.CurrentState.position), fwd, out Vector3 target);
        aim = atGoal ? Flat(target - ball.CurrentState.position).normalized
                     : motor.AimDirection.sqrMagnitude > 0.01f ? motor.AimDirection : fwd;
        aimRight = Vector3.Cross(Vector3.up, aim);

        // Instante de contacto: el primero en que el cuerpo puede llegar a su posición de tiro junto al balón, con su
        // velocidad actual, su aceleración y su velocidad máxima
        BallPhysics.State s = ball.CurrentState, best = s;
        Vector3 playerPos = transform.position, playerVel = Flat(motor.Velocity);
        float accel = motor.Acceleration * 1.5f;
        float h = Time.fixedDeltaTime / normalSubsteps, t = 0f, next = minLeadTime, bestT = minLeadTime;
        Vector3 right0 = Vector3.Cross(Vector3.up, fwd);
        DribbleController.Foot bestFoot = preferredFoot;
        bool found = false;
        while (t < maxLeadTime && !found)
        {
            ball.Integrate(ref s, h);
            t += h;
            if (t < next) continue;
            next += 0.02f;

            // Pie: el preferido, salvo que el balón vaya claramente hacia el lado del otro
            float lateral = Vector3.Dot(Flat(s.position - (playerPos + playerVel * t)), right0);
            DribbleController.Foot f = preferredFoot == DribbleController.Foot.Derecho
                ? (lateral > -0.25f ? DribbleController.Foot.Derecho : DribbleController.Foot.Izquierdo)
                : (lateral < 0.25f ? DribbleController.Foot.Izquierdo : DribbleController.Foot.Derecho);
            float side = f == DribbleController.Foot.Derecho ? 1f : -1f;

            Vector3 target2 = s.position - aim * bodyBack - aimRight * side * bodySide;
            float gap = Flat(target2 - (playerPos + playerVel * t)).magnitude;   // corrección que necesita el cuerpo
            float reachable = 0.5f * accel * t * t;
            float height = s.position.y - ball.groundHeight - ball.radius;
            const float slack = 0.08f;   // lo que la pierna estira sin que el cuerpo llegue del todo

            found = gap <= reachable + slack && height < 0.5f && Flat(target2 - playerPos).magnitude <= motor.SprintSpeed * t + slack;
            if (found) { best = s; bestT = t; bestFoot = f; }
        }
        if (!found) return false;
        kickFoot = bestFoot;
        BallPhysics.State atContact = best;
        float lead = bestT;

        // Gesto ideal según el tipo de golpe (definido para pie derecho y espejado para el izquierdo)
        float sideSign = kickFoot == DribbleController.Foot.Derecho ? 1f : -1f;
        Vector3 n = Quaternion.AngleAxis(shotType.elevation, -aimRight) * aim;          // contacto bajo el centro → eleva
        n = Quaternion.AngleAxis(shotType.launchSide * sideSign, Vector3.up) * n;
        Vector3 sw = Quaternion.AngleAxis(shotType.brushYaw * sideSign, Vector3.up) * n; // barrido lateral → efecto
        Vector3 nSide = Vector3.Cross(Vector3.up, n).normalized;
        sw = Quaternion.AngleAxis(-shotType.brushPitch, nSide) * sw;                   // barrido por debajo → efecto atrás
        float speed = Mathf.Lerp(shotType.minFootSpeed, shotType.maxFootSpeed, power);
        if (atGoal) SolveGesture(atContact, target, speed, ref n, ref sw);
        nSide = Vector3.Cross(Vector3.up, n).normalized;
        // La potencia es relativa al balón: si se aleja, el pie debe ir más rápido para el mismo golpe
        speed += Mathf.Max(0f, Vector3.Dot(atContact.velocity, sw.normalized));

        report = new ShotReport
        {
            valid = true,
            type = shotType.name,
            foot = kickFoot == DribbleController.Foot.Derecho ? "derecho" : "izquierdo",
            power = power,
            atGoal = atGoal,
            target = target,
            idealOffset = ContactOffset(-n * ball.radius)
        };

        // Error humano sobre el gesto
        if (humanError)
        {
            float discomfort = Mathf.Clamp01((Vector3.Angle(fwd, aim) - 30f) / 90f)
                             + Mathf.Clamp01((Flat(atContact.velocity - motor.Velocity).magnitude - 2f) / 6f);
            float k = (1f + 1.5f * power * power) * (kickFoot != preferredFoot ? weakFootFactor : 1f) * (1f + discomfort);
            float e1 = Gauss() * angleError * k, e2 = Gauss() * angleError * k, e3 = Gauss() * angleError * k;
            n = Quaternion.AngleAxis(e1, Vector3.up) * Quaternion.AngleAxis(e2, nSide) * n;
            sw = Quaternion.AngleAxis(e1 + e3, Vector3.up) * Quaternion.AngleAxis(e2, nSide) * sw;
            float se = Gauss() * speedError * k, te = Gauss() * timingError * k;
            // El ojo corrige el pie hasta el final: si el balón cruza, el despiste queda en unos centímetros de contacto
            Vector3 along = Flat(sw).normalized;
            float crossing = (Flat(atContact.velocity) - along * Vector3.Dot(Flat(atContact.velocity), along)).magnitude;
            if (crossing > 0.1f) te = Mathf.Clamp(te, -MaxMishit / crossing, MaxMishit / crossing);
            speed *= 1f + se;
            lead = Mathf.Max(minLeadTime * 0.5f, lead + te);
            report.appliedAngleError = Mathf.Sqrt(e1 * e1 + e2 * e2);
            report.appliedSpeedError = se;
            report.appliedTimingError = te;
        }

        // Pose del botín en el contacto: su superficie con normal n toca el balón en el punto previsto
        Vector3 contact = atContact.position - n * ball.radius;
        bool rightKick = kickFoot == DribbleController.Foot.Derecho;
        CapsuleCollider boot = rightKick ? rightBoot : leftBoot;
        if (shotType.surface == FootSurface.Empeine && InstepGeometry(rightKick, boot, out Vector3 topPoint, out Vector3 topNormal))
        {
            // Empeine: la placa inclinada de los cordones mira en la dirección n
            Vector3 side = Vector3.Cross(Vector3.up, n).normalized;
            Quaternion facingN = Quaternion.LookRotation(Vector3.Cross(side, n), n);
            footRotation = facingN * Quaternion.FromToRotation(topNormal, Vector3.up);
            ankleAtContact = contact - footRotation * topPoint;
        }
        else
        {
            footRotation = FootRotation(shotType.surface, kickFoot, n);
            BootGeometry(boot, shotType.sweetSpot, out Vector3 axisPoint, out float radius);
            ankleAtContact = contact - n * radius - footRotation * axisPoint;
        }
        report.plannedFootSpeed = speed;
        report.plannedAnkleHeight = ankleAtContact.y - ball.groundHeight;

        swingDir = sw.normalized;
        footSpeed = speed;
        // Swing: curva desde atrás y arriba hasta el punto más bajo, y luego un tramo recto hasta el balón.
        // Así en el contacto el pie va exactamente en la dirección del golpe y un pequeño desfase de timing
        // solo adelanta o atrasa el contacto a lo largo de esa recta, sin cambiar la altura a la que golpea.
        float v = Mathf.Max(speed, 1f);
        float curve = swingLength, straight = straightLength;
        float available = Mathf.Max(0.04f, lead - 0.05f);
        float needed = (curve + straight) / v;
        if (needed > available) { float k = available / needed; curve *= k; straight *= k; }
        swingLow = ankleAtContact - swingDir * straight;
        swingStart = swingLow - swingDir * curve + Vector3.up * 0.2f;
        swingCtrl = swingLow - swingDir * curve * 0.5f;     // tangente final = swingDir, velocidad final = speed

        // Pie de apoyo al lado del balón
        plantPos = atContact.position - aimRight * sideSign * plantSide - aim * plantBack;
        plantPos.y = ball.groundHeight + AnkleHeight(kickFoot == DribbleController.Foot.Derecho ? leftBoot : rightBoot);
        plantRotation = Quaternion.LookRotation(aim, Vector3.up);

        // Donde debe estar el cuerpo en el contacto: detrás del balón y hacia el lado del pie de apoyo
        bodyTarget = atContact.position - aim * bodyBack - aimRight * sideSign * bodySide;

        Transform ankle = animator.GetBoneTransform(kickFoot == DribbleController.Foot.Derecho ? HumanBodyBones.RightFoot : HumanBodyBones.LeftFoot);
        startLocal = transform.InverseTransformPoint(ankle.position);

        tStart = now;
        tContact = now + lead;
        tLow = tContact - straight / v;
        tSwing = tLow - curve / v;
        tEnd = tContact + followThroughTime;
        trackUntil = tContact + 6f;
        // El cuerpo solo se abre lo que haga falta para que el golpe salga cómodo
        float turn = Vector3.SignedAngle(fwd, aim, Vector3.up);
        bodyFacing = Quaternion.AngleAxis(Mathf.Sign(turn) * Mathf.Max(0f, Mathf.Abs(turn) - Config.maxOpenBody), Vector3.up) * fwd;
        runVelocity = Flat(motor.Velocity);
        clipPlayed = false;
        phase = Phase.Executing;
        tracking = true;
        return true;
    }

    Vector3 HipWorld(Vector3 bodyPos, Quaternion bodyRot) =>
        bodyPos + bodyRot * (kickFoot == DribbleController.Foot.Derecho ? rightHipLocal : leftHipLocal);

    /// <summary>
    /// Acomoda el cuerpo para el golpe: inclina el tronco, abre o cierra la cadera, se inclina lateralmente y, si la
    /// pierna no llega al punto de contacto, adelanta el cuerpo y baja la cadera (la pierna de apoyo se flexiona sola
    /// porque su pie está plantado). Todo escalado por el peso del gesto. Devuelve la cadera de la pierna que golpea.
    /// </summary>
    Vector3 ApplyPosture(float weight)
    {
        Vector3 bodyPos = animator.bodyPosition;
        Quaternion bodyRot = animator.bodyRotation;
        if (weight <= 0f) return HipWorld(bodyPos, bodyRot);

        float sideSign = kickFoot == DribbleController.Foot.Derecho ? 1f : -1f;
        Quaternion lean = Quaternion.AngleAxis(shotType.hipYaw * sideSign, Vector3.up)
                        * Quaternion.AngleAxis(-shotType.torsoPitch, aimRight)
                        * Quaternion.AngleAxis(shotType.torsoRoll * sideSign, aim);
        Quaternion rot = Quaternion.Slerp(bodyRot, lean * bodyRot, weight);

        // Alcance: distancia de la cadera al tobillo en el instante de contacto
        Vector3 hip = HipWorld(bodyPos, rot);
        float reach = (kickFoot == DribbleController.Foot.Derecho ? rightLeg : leftLeg) * reachFraction;
        Vector3 toAnkle = ankleAtContact - hip;
        Vector3 horizontal = Flat(toAnkle);
        float dh = horizontal.magnitude;

        Vector3 shift = Vector3.zero;
        if (dh > reach * 0.85f)   // el balón queda lejos: adelantar el cuerpo
            shift = horizontal.normalized * Mathf.Min(maxBodyShift, dh - reach * 0.85f);
        dh = Flat(ankleAtContact - (hip + shift)).magnitude;

        float dy = hip.y - ankleAtContact.y;
        float allowed = Mathf.Sqrt(Mathf.Max(reach * reach - dh * dh, 0f));
        float lower = Mathf.Clamp(dy - allowed, 0f, maxLowering);   // bajar la cadera lo necesario

        animator.bodyRotation = rot;
        animator.bodyPosition = bodyPos + (shift - Vector3.up * lower) * weight;
        if (weight > 0.99f && !report.contacted) { report.hipLowering = lower; report.bodyShift = shift.magnitude; }
        return HipWorld(animator.bodyPosition, rot);
    }

    /// <summary>Orientación del pie (marco Humanoid: Z = punta, Y = arriba) para que la superficie elegida tenga normal n.</summary>
    static Quaternion FootRotation(FootSurface surface, DribbleController.Foot foot, Vector3 n)
    {
        bool right = foot == DribbleController.Foot.Derecho;
        if (surface == FootSurface.Empeine)
        {
            // Empeine (cordones) mirando al balón: la punta apunta hacia abajo, perpendicular a n
            Vector3 side = Vector3.Cross(Vector3.up, n).normalized;
            return Quaternion.LookRotation(Vector3.Cross(side, n), n);
        }
        // Interior: cara interna hacia el balón (−X en el pie derecho). Exterior: cara externa.
        Vector3 rightAxis = (surface == FootSurface.Interior) == right ? -n : n;
        Vector3 forward = Vector3.Cross(rightAxis, Vector3.up).normalized;
        return Quaternion.LookRotation(forward, Vector3.Cross(forward, rightAxis));
    }

    /// <summary>Punto del eje del botín en la zona de golpeo y radio, en metros y en el marco del pie.</summary>
    static void BootGeometry(CapsuleCollider boot, float sweetSpot, out Vector3 axisPoint, out float radius)
    {
        if (boot == null) { axisPoint = new Vector3(0f, -0.035f, sweetSpot); radius = 0.045f; return; }
        float s = boot.transform.lossyScale.x;
        axisPoint = new Vector3(boot.center.x * s, boot.center.y * s, sweetSpot);
        radius = boot.radius * s;
    }

    /// <summary>Centro de la cara superior de la placa del empeine y su normal, en metros y en el marco del pie.</summary>
    bool InstepGeometry(bool right, CapsuleCollider boot, out Vector3 point, out Vector3 normal)
    {
        Transform plate = right ? rightInstep : leftInstep;
        BoxCollider box = right ? rightInstepBox : leftInstepBox;
        point = Vector3.zero; normal = Vector3.up;
        if (plate == null || box == null || boot == null) return false;
        Transform foot = boot.transform;
        Quaternion inv = Quaternion.Inverse(foot.rotation);
        Vector3 topWorld = plate.TransformPoint(box.center + Vector3.up * box.size.y * 0.5f);
        point = inv * (topWorld - foot.position);
        normal = inv * (plate.rotation * Vector3.up);
        return true;
    }

    float LegLength(HumanBodyBones hip, HumanBodyBones knee, HumanBodyBones ankle, float fallback)
    {
        Transform a = animator.GetBoneTransform(hip), b = animator.GetBoneTransform(knee), c = animator.GetBoneTransform(ankle);
        return a != null && b != null && c != null ? Vector3.Distance(a.position, b.position) + Vector3.Distance(b.position, c.position) : fallback;
    }

    static float AnkleHeight(CapsuleCollider boot)
    {
        if (boot == null) return 0.08f;
        float s = boot.transform.lossyScale.x;
        return -boot.center.y * s + boot.radius * s;
    }

    Vector2 ContactOffset(Vector3 fromCenter) =>
        new Vector2(Vector3.Dot(fromCenter, aimRight), Vector3.Dot(fromCenter, Vector3.up));

    // ───────────────────────────── IK ─────────────────────────────

    void OnAnimatorIK(int layerIndex)
    {
        // Mientras no se tira (y el jugador va despacio) se mide dónde está cada cadera respecto al centro del cuerpo
        if (phase != Phase.Executing && motor != null && motor.Velocity.magnitude < 0.5f)
        {
            Quaternion inv = Quaternion.Inverse(animator.bodyRotation);
            if (rightHip != null) rightHipLocal = Vector3.Lerp(rightHipLocal, inv * (rightHip.position - animator.bodyPosition), 0.1f);
            if (leftHip != null) leftHipLocal = Vector3.Lerp(leftHipLocal, inv * (leftHip.position - animator.bodyPosition), 0.1f);
        }
        if (phase != Phase.Executing) return;
        // Esta pose la lee el balón en el paso siguiente, y la recorre desde la anterior mientras él avanza otro paso: se
        // adelanta dos para que el pie y el balón coincidan en el mismo instante (a 5 m/s, un paso son 5 cm)
        float t = Time.fixedTime + 2f * Time.fixedDeltaTime;

        AvatarIKGoal kick = kickFoot == DribbleController.Foot.Derecho ? AvatarIKGoal.RightFoot : AvatarIKGoal.LeftFoot;
        AvatarIKGoal plant = kickFoot == DribbleController.Foot.Derecho ? AvatarIKGoal.LeftFoot : AvatarIKGoal.RightFoot;

        Vector3 pos;
        float w;
        if (t < tSwing)
        {
            float k = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(tStart, tSwing, t));         // preparación
            pos = Vector3.Lerp(transform.TransformPoint(startLocal), swingStart, k);
            w = k;
        }
        else if (t < tLow)
        {
            float u = Mathf.InverseLerp(tSwing, tLow, t);                                       // swing (curva)
            pos = (1f - u) * (1f - u) * swingStart + 2f * (1f - u) * u * swingCtrl + u * u * swingLow;
            w = 1f;
        }
        else if (t < tContact)
        {
            pos = swingLow + swingDir * footSpeed * (t - tLow);                                 // tramo recto
            w = 1f;
        }
        else
        {
            float k = Mathf.InverseLerp(tContact, tEnd, t);                                     // acompañamiento: sigue recto y luego sube
            pos = ankleAtContact + swingDir * footSpeed * (t - tContact) * (1f - 0.6f * k) + Vector3.up * 0.3f * k * k;
            w = 1f - Mathf.SmoothStep(0f, 1f, k);
        }
        animator.SetIKPositionWeight(kick, w);
        animator.SetIKRotationWeight(kick, w);
        animator.SetIKPosition(kick, pos);
        animator.SetIKRotation(kick, footRotation);

        Vector3 hipWorld = adjustPosture ? ApplyPosture(w) : HipWorld(animator.bodyPosition, animator.bodyRotation);

        // Rodilla: hacia delante sobre el balón (empeine), hacia afuera (interior) o algo hacia adentro (exterior)
        float sideSign = kickFoot == DribbleController.Foot.Derecho ? 1f : -1f;
        Vector3 kneeDir = shotType.surface == FootSurface.Empeine ? aim + Vector3.up * 0.2f
                        : shotType.surface == FootSurface.Interior ? aimRight * sideSign * 0.8f + aim * 0.6f
                        : -aimRight * sideSign * 0.4f + aim * 0.9f;
        AvatarIKHint knee = kickFoot == DribbleController.Foot.Derecho ? AvatarIKHint.RightKnee : AvatarIKHint.LeftKnee;
        animator.SetIKHintPositionWeight(knee, w);
        animator.SetIKHintPosition(knee, (hipWorld + pos) * 0.5f + kneeDir.normalized * 0.4f);

        // El pie de apoyo se planta solo en el tramo final (antes, el cuerpo todavía se está acomodando)
        float pw = t < tContact - 0.05f ? Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(tContact - 0.22f, tContact - 0.05f, t))
                 : t < tContact + 0.1f ? 1f
                 : 1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(tContact + 0.1f, tEnd, t));
        animator.SetIKPositionWeight(plant, pw);
        animator.SetIKRotationWeight(plant, pw);
        animator.SetIKPosition(plant, plantPos);
        animator.SetIKRotation(plant, plantRotation);
    }

    // ───────────────────────────── Diagnóstico ─────────────────────────────

    void OnBallTouched(Collider c, Vector3 point, Vector3 impulse)
    {
        if (phase != Phase.Executing || report.contacted || c == null || !c.transform.IsChildOf(transform)) return;
        if (Time.fixedTime < tSwing - 0.05f) return;
        report.contacted = true;
        report.contactTime = Time.fixedTime;
        report.firstPart = c.gameObject.name.StartsWith("Contacto_") ? c.gameObject.name.Substring(9) : c.gameObject.name;
        report.actualOffset = ContactOffset(point - ball.CurrentState.position);
        var surface = c.GetComponent<BallSurface>();
        report.measuredFootSpeed = surface != null ? surface.LinearVelocity.magnitude : 0f;
        CapsuleCollider boot = kickFoot == DribbleController.Foot.Derecho ? rightBoot : leftBoot;
        report.orientationError = boot != null ? Quaternion.Angle(boot.transform.rotation, footRotation) : 0f;
        Transform ankleBone = animator.GetBoneTransform(kickFoot == DribbleController.Foot.Derecho ? HumanBodyBones.RightFoot : HumanBodyBones.LeftFoot);
        report.actualAnkleHeight = ankleBone != null ? ankleBone.position.y - ball.groundHeight : 0f;
    }

    void MeasureLaunch()
    {
        BallPhysics.State s = ball.CurrentState;
        Vector3 v = s.velocity;
        report.launched = true;
        report.speed = v.magnitude;
        report.launchAngle = v.magnitude > 0.1f ? Mathf.Asin(Mathf.Clamp(v.y / v.magnitude, -1f, 1f)) * Mathf.Rad2Deg : 0f;
        Vector3 dir = Flat(v).sqrMagnitude > 0.01f ? Flat(v).normalized : aim;
        Vector3 right = Vector3.Cross(Vector3.up, dir);
        report.sideSpin = Vector3.Dot(s.angularVelocity, Vector3.up) / (2f * Mathf.PI);      // − = curva a la izquierda
        report.backSpin = -Vector3.Dot(s.angularVelocity, right) / (2f * Mathf.PI);         // + = efecto hacia atrás
    }

    void CheckGoal()
    {
        if (report.finished) return;
        Vector3 p = ball.CurrentState.position;
        if (Mathf.Abs(p.z) < GoalLineZ + ball.radius) return;   // el balón debe cruzar la línea por completo
        float height = p.y - ball.groundHeight;
        bool inside = Mathf.Abs(p.x) < GoalHalfWidth - ball.radius && height < GoalHeight - ball.radius;
        if (inside) report.outcome = "¡GOL!";
        else if (height >= GoalHeight - ball.radius && Mathf.Abs(p.x) < GoalHalfWidth) report.outcome = $"Por encima del travesaño ({height - GoalHeight:F2} m)";
        else report.outcome = $"Fuera, a {Mathf.Abs(p.x) - GoalHalfWidth:F2} m del poste";
        report.finished = true;
    }

    // ───────────────────────────── Interfaz ─────────────────────────────

    void OnGUI()
    {
        if (controls == null || typeNames == null || types.Length == 0) return;   // solo el jugador humano muestra el panel
        if (typeNames.Length != types.Length) RefreshTypeNames();   // se añadieron o quitaron tipos en el asset
        DrawChargeBar();
        float w = 300f;
        GUILayout.BeginArea(new Rect(Screen.width - w - 10f, 10f, w, Screen.height - 20f), GUI.skin.box);

        GUILayout.Label("Tiro — mantén Espacio (mando: X / □), suelta para tirar");
        typeIndex = GUILayout.SelectionGrid(typeIndex, typeNames, 2);
        bool error = GUILayout.Toggle(humanError, " Error humano en el gesto");
        if (error != humanError) { humanError = error; Config.MarkDirty(); }

        Rect bar = GUILayoutUtility.GetRect(w - 20f, 16f);
        GUI.Box(bar, GUIContent.none);
        float shown = phase == Phase.Charging ? power : report.valid ? report.power : 0f;
        Color prev = GUI.color;
        GUI.color = Color.Lerp(Color.green, Color.red, shown);
        GUI.DrawTexture(new Rect(bar.x + 2f, bar.y + 2f, (bar.width - 4f) * shown, bar.height - 4f), Texture2D.whiteTexture);
        GUI.color = prev;
        GUILayout.Label($"Potencia: {shown * 100f:F0} %");

        if (report.valid)
        {
            GUILayout.Space(6);
            GUILayout.Label($"Último tiro: {report.type}, pie {report.foot}");
            if (humanError)
                GUILayout.Label($"Error del gesto: {report.appliedAngleError:F1}°, velocidad {report.appliedSpeedError * 100f:+0;-0} %, timing {report.appliedTimingError * 1000f:+0;-0} ms");

            GUILayout.Label("Contacto sobre el balón (visto desde atrás)\n○ intentado   ● real");
            DrawContactDiagram();

            if (!report.contacted) GUILayout.Label("Sin contacto todavía…");
            else
            {
                GUILayout.Label($"Pie en el contacto: {report.measuredFootSpeed:F1} m/s (pedido {report.plannedFootSpeed:F1})\n" +
                                $"Orientación del pie: {report.orientationError:F0}° respecto a la pedida\n" +
                                $"Tobillo en el contacto: {report.actualAnkleHeight * 100f:F1} cm del suelo (pedido {report.plannedAnkleHeight * 100f:F1})\n" +
                                $"Cadera bajada {report.hipLowering * 100f:F0} cm · cuerpo adelantado {report.bodyShift * 100f:F0} cm");
                Vector2 delta = (report.actualOffset - report.idealOffset) * 100f;
                GUILayout.Label($"Golpeó con: {report.firstPart}\nDiferencia: {Mathf.Abs(delta.x):F1} cm {(delta.x >= 0 ? "a la derecha" : "a la izquierda")}, " +
                                $"{Mathf.Abs(delta.y):F1} cm {(delta.y >= 0 ? "más arriba" : "más abajo")}");
            }
            if (report.launched)
            {
                string side = Mathf.Abs(report.sideSpin) < 0.3f ? "sin efecto lateral"
                            : $"{Mathf.Abs(report.sideSpin):F1} rev/s, curva a la {(report.sideSpin < 0f ? "izquierda" : "derecha")}";
                string back = Mathf.Abs(report.backSpin) < 0.3f ? "" : report.backSpin > 0f ? $", {report.backSpin:F1} rev/s atrás" : $", {-report.backSpin:F1} rev/s liftado";
                GUILayout.Label($"Salida: {report.speed * 3.6f:F0} km/h, {report.launchAngle:F1}°\nEfecto: {side}{back}");
            }
            if (!string.IsNullOrEmpty(report.outcome)) GUILayout.Label($"Resultado: {report.outcome}");
        }
        GUILayout.EndArea();
    }

    /// <summary>Barra grande en la parte inferior mientras se carga el tiro.</summary>
    void DrawChargeBar()
    {
        if (phase != Phase.Charging) return;
        float bw = Mathf.Min(420f, Screen.width * 0.5f), bh = 26f;
        Rect frame = new Rect((Screen.width - bw) * 0.5f, Screen.height - bh - 40f, bw, bh);
        Color prev = GUI.color;
        GUI.color = new Color(0f, 0f, 0f, 0.6f);
        GUI.DrawTexture(frame, Texture2D.whiteTexture);
        GUI.color = Color.Lerp(new Color(0.2f, 0.9f, 0.3f), new Color(1f, 0.25f, 0.15f), power);
        GUI.DrawTexture(new Rect(frame.x + 3f, frame.y + 3f, (frame.width - 6f) * power, frame.height - 6f), Texture2D.whiteTexture);
        GUI.color = prev;
        GUI.Label(new Rect(frame.x, frame.y - 22f, frame.width, 20f), $"{types[typeIndex].name} — potencia {power * 100f:F0} %");
    }

    void DrawContactDiagram()
    {
        const float size = 110f;
        GUILayout.BeginHorizontal();
        GUILayout.FlexibleSpace();
        Rect r = GUILayoutUtility.GetRect(size, size, GUILayout.Width(size), GUILayout.Height(size));
        GUILayout.FlexibleSpace();
        GUILayout.EndHorizontal();

        GUI.DrawTexture(r, ballTexture);
        float R = r.width * 0.5f;
        Vector2 Map(Vector2 o) => r.center + new Vector2(o.x, -o.y) / ball.radius * R;

        Color prev = GUI.color;
        Vector2 ideal = Map(report.idealOffset);
        GUI.color = Color.black;
        GUI.DrawTexture(new Rect(ideal.x - 8f, ideal.y - 8f, 16f, 16f), dotTexture);
        GUI.color = Color.white;
        GUI.DrawTexture(new Rect(ideal.x - 5f, ideal.y - 5f, 10f, 10f), dotTexture);
        if (report.contacted)
        {
            Vector2 real = Map(report.actualOffset);
            GUI.color = new Color(1f, 0.35f, 0.1f);
            GUI.DrawTexture(new Rect(real.x - 6f, real.y - 6f, 12f, 12f), dotTexture);
        }
        GUI.color = prev;
    }

    // ───────────────────────────── Utilidades ─────────────────────────────

    static Vector3 Flat(Vector3 v) => new Vector3(v.x, 0f, v.z);

    static float Gauss()
    {
        float u1 = Mathf.Max(1e-6f, 1f - UnityEngine.Random.value), u2 = UnityEngine.Random.value;
        return Mathf.Sqrt(-2f * Mathf.Log(u1)) * Mathf.Sin(2f * Mathf.PI * u2);
    }

    static Texture2D MakeCircleTexture(int size)
    {
        var tex = new Texture2D(size, size, TextureFormat.RGBA32, false);
        float c = (size - 1) * 0.5f, R = size * 0.5f - 1f;
        for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                float dx = x - c, dy = y - c, d = Mathf.Sqrt(dx * dx + dy * dy);
                Color col = d > R ? Color.clear
                          : d > R - 1.5f || Mathf.Abs(dx) < 0.6f || Mathf.Abs(dy) < 0.6f ? new Color(0.3f, 0.3f, 0.3f, 1f)
                          : new Color(0.92f, 0.92f, 0.92f, 0.95f);
                tex.SetPixel(x, y, col);
            }
        tex.Apply();
        return tex;
    }

    static Texture2D MakeDotTexture(int size)
    {
        var tex = new Texture2D(size, size, TextureFormat.RGBA32, false);
        float c = (size - 1) * 0.5f;
        for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
                tex.SetPixel(x, y, Vector2.Distance(new Vector2(x, y), new Vector2(c, c)) < size * 0.5f ? Color.white : Color.clear);
        tex.Apply();
        return tex;
    }
}
