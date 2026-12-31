using UnityEngine;

/// <summary>
/// Movimiento de un jugador. Recibe una intención (dirección y sprint) de quien lo controle, humano o IA, y decide
/// cómo llega el cuerpo hasta ella:
///  - acelerar, frenar y girar tienen límites distintos; a más velocidad, el giro es más abierto;
///  - el cuerpo mira hacia donde corre (con un pequeño adelanto), así que no se desliza de lado;
///  - en una media vuelta frena, pivota y sale;
///  - la cadencia de la animación sigue a la velocidad real para que los pies no patinen.
/// </summary>
[DefaultExecutionOrder(-50)]   // después de registrar los colliders del cuerpo (−100) y antes que el balón
public class PlayerMotor : MonoBehaviour
{
    public const string RunBlendParameter = "RunBlend", MotionRateParameter = "MotionRate",
                        MovingParameter = "Moving", BrakingParameter = "Braking",
                        KickRightState = "PaseRasoDerecho", KickLeftState = "PaseRasoIzquierdo",
                        RunKickRightState = "PaseCarreraDerecho", RunKickLeftState = "PaseCarreraIzquierdo",
                        ShotRightState = "TiroDerecho", ShotLeftState = "TiroIzquierdo", KickRateParameter = "KickRate",
                        ShuffleState = "Ajuste", ShufflingParameter = "Shuffling", ShuffleXParameter = "ShuffleX", ShuffleZParameter = "ShuffleZ";
    const float KickContactTime = 0.47f;      // instante del golpe en el clip "Soccer Pass", medido en el FBX
    const float KickRate = 1.25f;             // algo más vivo que el original, para que responda antes
    const float RunKickContactTime = 0.5f;    // ídem en "Chip", que cruza la pierna hacia dentro
    const float RunKickYaw = 25f;             // cuánto cruza: el pie derecho golpea hacia la izquierda
    const float ShotContactTime = 0.42f;      // ídem en "strike foward jog", el del tiro
    const float RunKickClipSpeed = 3f;        // velocidad a la que avanza ese clip mientras apoya
    const float ShuffleClipSpeed = 2.5f;      // velocidad media de los clips de paso lateral y hacia atrás
    const float AimGrace = 0.25f;             // una dirección pulsada hace menos de esto al pedir el pase era para apuntar
    const float MaxKickTwist = 40f;           // cuánto gira la cadera hacia donde pasa cuando corre hacia otro lado
    static readonly int RunBlendHash = Animator.StringToHash(RunBlendParameter), MotionRateHash = Animator.StringToHash(MotionRateParameter),
                        MovingHash = Animator.StringToHash(MovingParameter), BrakingHash = Animator.StringToHash(BrakingParameter),
                        KickRightHash = Animator.StringToHash(KickRightState), KickLeftHash = Animator.StringToHash(KickLeftState),
                        RunKickRightHash = Animator.StringToHash(RunKickRightState), RunKickLeftHash = Animator.StringToHash(RunKickLeftState),
                        ShotRightHash = Animator.StringToHash(ShotRightState), ShotLeftHash = Animator.StringToHash(ShotLeftState),
                        KickRateHash = Animator.StringToHash(KickRateParameter), ShufflingHash = Animator.StringToHash(ShufflingParameter),
                        ShuffleXHash = Animator.StringToHash(ShuffleXParameter), ShuffleZHash = Animator.StringToHash(ShuffleZParameter),
                        LocomotionHash = Animator.StringToHash("Locomocion"), LegacyGaitHash = Animator.StringToHash("Gait");
    const float BrakeAnimationSpeed = 2f;   // por debajo, detenerse no merece animación de frenada

    [Tooltip("Ajustes de movimiento de este jugador. Vacío = Resources/Ajustes/Movimiento")]
    public PlayerMovementConfig config;
    public PlayerMovementConfig Config => config != null ? config : config = TuningAsset.Load<PlayerMovementConfig>(PlayerMovementConfig.AssetName);

    /// <summary>Estado del cuerpo en la simulación.</summary>
    public struct Body
    {
        public Vector3 position, velocity;
        public float yaw;
        public bool reversing;
        public Vector3 Facing => Direction(yaw);
    }

    /// <summary>Velocidad actual (m/s, mundo).</summary>
    public Vector3 Velocity => body.velocity;
    /// <summary>Dirección hacia la que mira el cuerpo (unitaria, horizontal).</summary>
    public Vector3 Facing => Direction(body.yaw);
    /// <summary>Lo que marca el stick ahora mismo, aunque la carrera esté fijada por un pase: es la puntería.</summary>
    public Vector3 AimDirection => wish.sqrMagnitude > 0.01f ? wish.normalized : Vector3.zero;
    /// <summary>La carrera está fijada: el stick apunta, no mueve.</summary>
    public bool CourseHeld => courseHeld;
    /// <summary>Dirección en la que se le pide correr (unitaria) o cero si no hay entrada.</summary>
    public Vector3 InputDirection { get; private set; }
    /// <summary>Velocidad pedida (0 si no hay entrada).</summary>
    public float TargetSpeed { get; private set; }
    /// <summary>Está frenando para darse la vuelta.</summary>
    public bool IsReversing => body.reversing;
    public bool WantsSprint => sprint && TargetSpeed > 0f;
    public float SprintSpeed => Config.sprintSpeed;
    public float Acceleration => Config.acceleration;

    /// <summary>Control externo (p. ej. el tiro al acomodar el cuerpo): va a overrideVelocity y mira hacia overrideFacing.</summary>
    [System.NonSerialized] public bool movementOverride;
    [System.NonSerialized] public Vector3 overrideVelocity, overrideFacing;

    Body body;
    bool guided, facingHeld, shuffling;
    Vector3 guideVelocity, lookDirection;
    bool kickPlaying, runKick, kickRight;
    float kickContactAt = -10f, kickExitAt, kickTwist, kickTwistTarget;
    float motionRate = 1f, cycleLength = 0.6f;

    Animator animator;
    bool hasLocomotion, hasLegacyGait, hasShuffle, braking;
    Vector3 wish, smoothedAcceleration, trackedWish, settledWish, course;
    float wishChangedAt = -10f;
    bool courseHeld;
    object courseOwner;
    bool sprint;

    /// <summary>Intención de movimiento: dirección en el césped con magnitud 0–1 y si quiere correr a tope.</summary>
    public void SetInput(Vector3 direction, bool wantsSprint)
    {
        direction.y = 0f;
        wish = Vector3.ClampMagnitude(direction, 1f);
        sprint = wantsSprint;
    }

    /// <summary>
    /// Sigue con la carrera que llevaba y deja el stick libre para apuntar, hasta ReleaseCourse. Si la dirección acaba de
    /// cambiar, ese cambio ya era la puntería: vale la carrera anterior.
    /// </summary>
    public void HoldCourse(object by, Vector3 ballVelocity)
    {
        courseOwner = by;
        if (courseHeld) return;
        TrackWish(Time.fixedTime);
        course = Time.fixedTime - wishChangedAt < AimGrace ? settledWish : wish;
        // Pero si el balón ya salió hacia la dirección nueva, esa es la carrera: volver a la anterior lo separaría de él
        if (course != wish && wish.sqrMagnitude > 0.01f && ballVelocity.magnitude > 1.5f)
        {
            float toWish = Vector3.Angle(ballVelocity, wish), toCourse = course.sqrMagnitude > 0.01f ? Vector3.Angle(ballVelocity, course) : 180f;
            if (toWish < 40f && toWish < toCourse) course = wish;
        }
        // Si el cuerpo ya había girado de verdad, continúa por donde va en vez de volver atrás
        if (course.sqrMagnitude > 0.01f && Velocity.magnitude > 1.5f && Vector3.Angle(course, Velocity) > 60f)
            course = Velocity.normalized * course.magnitude;
        courseHeld = true;
    }

    /// <summary>Espera en el sitio (p. ej. un pase de primera) con el stick libre para apuntar.</summary>
    public void HoldStill(object by) { courseOwner = by; course = Vector3.zero; courseHeld = true; }

    /// <summary>Solo la suelta quien la fijó el último: un tiro que reemplaza a un pase se queda con la carrera.</summary>
    public void ReleaseCourse(object by) { if (courseOwner == by) courseHeld = false; }

    void TrackWish(float now)
    {
        if ((wish - trackedWish).sqrMagnitude > 0.04f)
        {
            if (now - wishChangedAt >= AimGrace) settledWish = trackedWish;   // pasar por la diagonal no cuenta como carrera
            wishChangedAt = now;
            trackedWish = wish;
        }
        else if (now - wishChangedAt >= AimGrace) settledWish = trackedWish;
    }

    /// <summary>Durante el próximo paso corre con esta velocidad en lugar de la pedida (la conducción lo usa para llegar al balón).
    /// Respeta los mismos límites de aceleración y giro.</summary>
    public void Guide(Vector3 velocity) { guided = true; facingHeld = shuffling = false; guideVelocity = velocity; }

    /// <summary>Durante el próximo paso corre con esta velocidad mirando hacia 'facing', aunque no sea hacia donde va.</summary>
    public void Carry(Vector3 velocity, Vector3 facing) { guided = facingHeld = true; shuffling = false; guideVelocity = velocity; lookDirection = facing; }

    /// <summary>Durante el próximo paso se recoloca a pasos cortos sin dejar de mirar hacia 'facing'.</summary>
    public void Shuffle(Vector3 velocity, Vector3 facing) { guided = facingHeld = shuffling = true; guideVelocity = velocity; lookDirection = facing; }

    /// <summary>Si en el próximo paso está quieto, gira para mirar hacia allí.</summary>
    public void LookAt(Vector3 direction) { lookDirection = direction; }

    /// <summary>Reproduce el pase (parado o en carrera) con ese pie para que el contacto caiga dentro de 'lead' segundos.
    /// 'power' (0–1) alarga el acompañamiento de la pierna. False si el Animator no tiene el clip: entonces el gesto lo
    /// hace solo la IK.</summary>
    public bool PlayKick(bool rightFoot, float lead, Vector3 direction, float power)
    {
        if (animator == null) return false;
        bool running = Velocity.magnitude > 1.5f;
        int state = running ? (rightFoot ? RunKickRightHash : RunKickLeftHash) : (rightFoot ? KickRightHash : KickLeftHash);
        if (!animator.HasState(0, state)) return false;
        kickContactAt = Time.fixedTime + lead;
        kickPlaying = true;
        runKick = running;
        kickRight = rightFoot;
        // En carrera el clip va a su ritmo, para que el pie de apoyo no patine. Empieza donde haga falta para que el golpe
        // caiga a tiempo; si sobra tiempo, se ve el gesto entero
        float contact = running ? RunKickContactTime : KickContactTime;
        float rate = running ? Mathf.Clamp(Velocity.magnitude / RunKickClipSpeed, 1f, 1.6f) : KickRate;
        rate = Mathf.Min(rate, contact / Mathf.Max(0.01f, lead));
        animator.SetFloat(KickRateHash, rate);
        animator.CrossFadeInFixedTime(state, 0.08f, 0, Mathf.Max(0f, contact - lead * rate));
        kickExitAt = kickContactAt + (running ? Mathf.Lerp(0.05f, 0.14f, power) : 0.12f);   // un pase no levanta la pierna como un tiro
        kickTwistTarget = 0f;
        if (running) kickTwistTarget = Mathf.Clamp(Vector3.SignedAngle(Facing, direction, Vector3.up) + (rightFoot ? RunKickYaw : -RunKickYaw), -MaxKickTwist, MaxKickTwist);
        return true;
    }

    /// <summary>Reproduce el tiro con ese pie para que el golpe caiga dentro de 'lead' segundos. La pierna acompaña entera.</summary>
    public bool PlayShot(bool rightFoot, float lead)
    {
        int state = rightFoot ? ShotRightHash : ShotLeftHash;
        if (animator == null || !animator.HasState(0, state)) return false;
        kickContactAt = Time.fixedTime + lead;
        kickPlaying = runKick = true;
        kickRight = rightFoot;
        kickTwistTarget = 0f;
        float rate = Mathf.Min(Mathf.Clamp(Velocity.magnitude / RunKickClipSpeed, 1.2f, 1.6f), ShotContactTime / Mathf.Max(0.01f, lead));
        animator.SetFloat(KickRateHash, rate);
        animator.CrossFadeInFixedTime(state, 0.08f, 0, Mathf.Max(0f, ShotContactTime - lead * rate));
        kickExitAt = kickContactAt + 0.3f;
        return true;
    }

    /// <summary>Dónde estará el cuerpo dentro de 'time' segundos si se mantiene la intención actual.</summary>
    public Body Predict(float time) => Predict(time, InputDirection * TargetSpeed);

    /// <summary>Igual, pero suponiendo que quiere ir a 'desired' en lugar de a lo que pide ahora.</summary>
    public Body Predict(float time, Vector3 desired)
    {
        Body b = body;
        b.position = transform.position;
        Advance(ref b, time, desired);
        return b;
    }

    /// <summary>Adelanta una predicción otros 'time' segundos (más barato que volver a predecir desde el principio).</summary>
    public void Advance(ref Body b, float time) => Advance(ref b, time, InputDirection * TargetSpeed);

    public void Advance(ref Body b, float time, Vector3 desired)
    {
        const float step = 0.02f;
        for (float t = 0f; t < time - 1e-4f; t += step) Step(ref b, desired, Config, Mathf.Min(step, time - t));
    }

    /// <summary>Fase de la zancada dentro de 'time' segundos (0–1) y su duración. False si no está corriendo.</summary>
    public bool TryGetStride(float time, out float phase)
    {
        phase = 0f;
        if (animator == null || !hasLocomotion || animator.IsInTransition(0)) return false;
        AnimatorStateInfo info = animator.GetCurrentAnimatorStateInfo(0);
        if (info.shortNameHash != LocomotionHash) return false;
        phase = Mathf.Repeat(info.normalizedTime + time * motionRate / Mathf.Max(0.05f, cycleLength), 1f);
        return true;
    }

    void Awake()
    {
        animator = GetComponent<Animator>();
        Vector3 f = transform.forward;
        body.yaw = Yaw(f);
        if (animator == null || animator.runtimeAnimatorController == null) return;
        animator.applyRootMotion = false;
        foreach (AnimatorControllerParameter p in animator.parameters)
        {
            if (p.nameHash == MotionRateHash) hasLocomotion = true;
            if (p.nameHash == LegacyGaitHash) hasLegacyGait = true;
            if (p.nameHash == ShufflingHash) hasShuffle = true;
        }
        if (!hasLocomotion)
            Debug.LogWarning("PlayerMotor: el Animator es el antiguo y los pies patinarán. Ejecuta Fútbol > 5. Actualizar jugador.", this);
    }

    void FixedUpdate()
    {
        float dt = Time.fixedDeltaTime;
        PlayerMovementConfig c = Config;
        TrackWish(Time.fixedTime);
        Vector3 run = courseHeld ? course : wish;
        bool hasInput = run.sqrMagnitude > 0.01f;
        InputDirection = hasInput ? run.normalized : Vector3.zero;
        TargetSpeed = hasInput ? (sprint ? c.sprintSpeed : c.jogSpeed) * run.magnitude : 0f;

        Vector3 before = body.velocity;
        body.position = transform.position;
        if (movementOverride)
        {
            body.reversing = facingHeld = shuffling = false;
            body.velocity = Vector3.MoveTowards(body.velocity, overrideVelocity, c.acceleration * 1.5f * dt);
            if (overrideFacing.sqrMagnitude > 0.01f) body.yaw = Mathf.MoveTowardsAngle(body.yaw, Yaw(overrideFacing), c.turnSpeed * dt);
            body.position += body.velocity * dt;
        }
        else
        {
            Vector3 desired = guided ? guideVelocity : InputDirection * TargetSpeed;
            hasInput = desired.sqrMagnitude > 0.01f;   // corriendo hacia el balón no es frenar, aunque se haya soltado el stick
            float yaw = body.yaw;
            Step(ref body, desired, c, dt);
            if (facingHeld)
                body.yaw = Mathf.Repeat(Mathf.MoveTowardsAngle(yaw, Yaw(lookDirection), c.turnSpeed * dt), 360f);
            else if (!hasInput && lookDirection.sqrMagnitude > 0.01f && body.velocity.magnitude < 1.5f)
                body.yaw = Mathf.Repeat(Mathf.MoveTowardsAngle(body.yaw, Yaw(lookDirection), c.turnSpeed * dt), 360f);
        }
        lookDirection = Vector3.zero;

        transform.SetPositionAndRotation(body.position, Quaternion.Euler(0f, body.yaw, 0f));
        smoothedAcceleration = Vector3.Lerp(smoothedAcceleration, (Velocity - before) / dt, 1f - Mathf.Exp(-dt / 0.06f));
        UpdateAnimator(c, hasInput, dt);
        guided = facingHeld = shuffling = false;
    }

    // ───────────────────────────── Simulación ─────────────────────────────

    /// <summary>Un paso del cuerpo hacia la velocidad pedida. No toca la escena: sirve igual para mover y para predecir.</summary>
    public static void Step(ref Body b, Vector3 desired, PlayerMovementConfig c, float dt)
    {
        UpdateReversal(ref b, desired, c);
        b.velocity = NextVelocity(b, desired, c, dt);
        b.yaw = Mathf.Repeat(NextYaw(b, desired, c, dt), 360f);
        b.position += b.velocity * dt;
    }

    static void UpdateReversal(ref Body b, Vector3 desired, PlayerMovementConfig c)
    {
        float speed = b.velocity.magnitude;
        if (desired.sqrMagnitude < 0.01f || speed < 0.5f) { b.reversing = false; return; }
        float angle = Vector3.Angle(b.velocity, desired);
        if (!b.reversing) b.reversing = speed > c.reversalMinSpeed && angle > c.reversalAngle;
        else if (angle < 90f) b.reversing = false;   // cambió de idea
    }

    static Vector3 NextVelocity(Body b, Vector3 desired, PlayerMovementConfig c, float dt)
    {
        if (b.reversing) return Vector3.MoveTowards(b.velocity, Vector3.zero, c.braking * dt);

        Vector3 change = desired - b.velocity;
        float speed = b.velocity.magnitude;
        if (speed < 0.5f) return b.velocity + Vector3.ClampMagnitude(change, c.acceleration * dt);

        // Límite en elipse: a lo largo de la carrera manda acelerar o frenar; de lado, el agarre
        Vector3 forward = b.velocity / speed;
        float along = Vector3.Dot(change, forward);
        float side = (change - along * forward).magnitude;
        float x = along / ((along > 0f ? c.acceleration : c.braking) * dt), y = side / (c.grip * dt);
        float used = Mathf.Sqrt(x * x + y * y);
        return used <= 1f ? b.velocity + change : b.velocity + change / used;
    }

    static float NextYaw(Body b, Vector3 desired, PlayerMovementConfig c, float dt)
    {
        float speed = b.velocity.magnitude;
        bool asked = desired.sqrMagnitude > 0.01f;
        if (b.reversing)
            return speed < c.pivotSpeed ? Mathf.MoveTowardsAngle(b.yaw, Yaw(desired), c.pivotTurnSpeed * dt)
                                        : Mathf.MoveTowardsAngle(b.yaw, Yaw(b.velocity), c.turnSpeed * dt);
        if (speed > 1.5f)
        {
            float run = Yaw(b.velocity), target = run;
            if (asked) target += Mathf.Clamp(Mathf.DeltaAngle(run, Yaw(desired)), -c.facingLead, c.facingLead);
            // Justo después de pivotar sigue girando rápido hasta alinearse
            float rate = Mathf.Abs(Mathf.DeltaAngle(b.yaw, target)) > 60f ? c.pivotTurnSpeed : c.turnSpeed;
            return Mathf.MoveTowardsAngle(b.yaw, target, rate * dt);
        }
        return asked ? Mathf.MoveTowardsAngle(b.yaw, Yaw(desired), c.pivotTurnSpeed * dt) : b.yaw;
    }

    static float Yaw(Vector3 v) => Mathf.Atan2(v.x, v.z) * Mathf.Rad2Deg;

    static Vector3 Direction(float degrees) =>
        new Vector3(Mathf.Sin(degrees * Mathf.Deg2Rad), 0f, Mathf.Cos(degrees * Mathf.Deg2Rad));

    // ───────────────────────────── Animación ─────────────────────────────

    void UpdateAnimator(PlayerMovementConfig c, bool hasInput, float dt)
    {
        if (animator == null) return;
        float speed = Velocity.magnitude;
        if (!hasLocomotion)
        {
            if (hasLegacyGait)
                animator.SetFloat(LegacyGaitHash, speed <= c.jogSpeed ? speed / Mathf.Max(0.01f, c.jogSpeed)
                    : 1f + Mathf.Clamp01((speed - c.jogSpeed) / Mathf.Max(0.01f, c.sprintSpeed - c.jogSpeed)), 0.1f, dt);
            return;
        }

        // Frenada: se activa yendo rápido y se mantiene hasta casi detenerse o volver a pedir dirección
        bool wantsBrake = !movementOverride && !shuffling && (IsReversing || !hasInput);
        braking = wantsBrake && (braking ? speed > 0.2f : speed > BrakeAnimationSpeed);

        float blend = Mathf.Clamp01((speed - c.jogClipSpeed) / Mathf.Max(0.01f, c.runClipSpeed - c.jogClipSpeed));
        animator.SetFloat(RunBlendHash, blend);
        motionRate = MotionRate(c, speed, blend);
        cycleLength = Mathf.Lerp(c.jogClipLength, c.runClipLength, blend);
        animator.SetFloat(MotionRateHash, motionRate);
        animator.SetBool(MovingHash, speed > 0.4f || (hasInput && !movementOverride));
        animator.SetBool(BrakingHash, braking);

        // Pasos de ajuste: las piernas van hacia donde se desplaza, el cuerpo sigue mirando al balón
        bool steps = hasShuffle && shuffling && speed > 0.3f;
        if (hasShuffle) animator.SetBool(ShufflingHash, steps);
        if (steps)
        {
            Vector3 local = Quaternion.Inverse(transform.rotation) * (Velocity / speed);
            animator.SetFloat(ShuffleXHash, local.x, 0.06f, dt);
            animator.SetFloat(ShuffleZHash, local.z, 0.06f, dt);
            motionRate = Mathf.Clamp(speed / ShuffleClipSpeed, 0.6f, 1.8f);
            animator.SetFloat(MotionRateHash, motionRate);
        }

        // Tras el golpe, si sigue o echa a correr, entra en la zancada con esa pierna delante, que es donde la dejó el pase.
        // Si se queda quieto, el gesto termina solo
        float now = Time.fixedTime;
        if (kickPlaying && now >= kickExitAt)
        {
            bool leaves = hasInput || speed > 0.4f;
            if (leaves) animator.CrossFadeInFixedTime(LocomotionHash, 0.2f, 0, (kickRight ? 0.75f : 0.25f) * cycleLength);
            if (leaves || runKick || now > kickContactAt + 0.8f) kickPlaying = false;
        }
        float twist = kickPlaying && runKick ? kickTwistTarget : 0f;
        kickTwist = Mathf.MoveTowards(kickTwist, twist, 200f * dt);
    }

    /// <summary>Ritmo de reproducción con el que los pies apoyados van a la velocidad del suelo. Al mezclar dos clips,
    /// Unity promedia sus zancadas y sus duraciones por separado, y de ahí sale la velocidad natural de la mezcla.</summary>
    public static float MotionRate(PlayerMovementConfig c, float speed, float blend)
    {
        float stride = Mathf.Lerp(c.jogClipSpeed * c.jogClipLength, c.runClipSpeed * c.runClipLength, blend);
        float length = Mathf.Lerp(c.jogClipLength, c.runClipLength, blend);
        return Mathf.Clamp(speed * length / Mathf.Max(0.01f, stride), 0.5f, 1.8f);
    }

    /// <summary>Inclina el cuerpo hacia donde acelera: adelante al arrancar, atrás al frenar y hacia dentro en las curvas.</summary>
    void OnAnimatorIK(int layerIndex)
    {
        if (layerIndex != 0 || movementOverride) return;
        if (Mathf.Abs(kickTwist) > 0.1f) animator.bodyRotation = Quaternion.AngleAxis(kickTwist, Vector3.up) * animator.bodyRotation;
        if (Config.maxLean <= 0f) return;
        float amount = Mathf.Clamp01(smoothedAcceleration.magnitude / Mathf.Max(1f, Config.acceleration));
        if (amount < 0.02f) return;
        Quaternion lean = Quaternion.AngleAxis(Config.maxLean * amount, Vector3.Cross(Vector3.up, smoothedAcceleration.normalized));
        Vector3 pivot = transform.position;   // se inclina desde los pies, no desde la cadera
        animator.bodyPosition = pivot + lean * (animator.bodyPosition - pivot);
        animator.bodyRotation = lean * animator.bodyRotation;
    }
}
