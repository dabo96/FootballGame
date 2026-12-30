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
                        MovingParameter = "Moving", BrakingParameter = "Braking";
    static readonly int RunBlendHash = Animator.StringToHash(RunBlendParameter), MotionRateHash = Animator.StringToHash(MotionRateParameter),
                        MovingHash = Animator.StringToHash(MovingParameter), BrakingHash = Animator.StringToHash(BrakingParameter),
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
    /// <summary>Dirección pedida (unitaria) o cero si no hay entrada.</summary>
    public Vector3 InputDirection { get; private set; }
    /// <summary>Velocidad pedida (0 si no hay entrada).</summary>
    public float TargetSpeed { get; private set; }
    /// <summary>Está frenando para darse la vuelta.</summary>
    public bool IsReversing => body.reversing;
    public float SprintSpeed => Config.sprintSpeed;
    public float Acceleration => Config.acceleration;

    /// <summary>Control externo (p. ej. el tiro al acomodar el cuerpo): va a overrideVelocity y mira hacia overrideFacing.</summary>
    [System.NonSerialized] public bool movementOverride;
    [System.NonSerialized] public Vector3 overrideVelocity, overrideFacing;

    Body body;
    bool guided;
    Vector3 guideVelocity;
    float motionRate = 1f, cycleLength = 0.6f;

    Animator animator;
    bool hasLocomotion, hasLegacyGait, braking;
    Vector3 wish, smoothedAcceleration;
    bool sprint;

    /// <summary>Intención de movimiento: dirección en el césped con magnitud 0–1 y si quiere correr a tope.</summary>
    public void SetInput(Vector3 direction, bool wantsSprint)
    {
        direction.y = 0f;
        wish = Vector3.ClampMagnitude(direction, 1f);
        sprint = wantsSprint;
    }

    /// <summary>Durante el próximo paso corre con esta velocidad en lugar de la pedida (la conducción lo usa para llegar al balón).
    /// Respeta los mismos límites de aceleración y giro.</summary>
    public void Guide(Vector3 velocity) { guided = true; guideVelocity = velocity; }

    /// <summary>Dónde estará el cuerpo dentro de 'time' segundos si se mantiene la intención actual.</summary>
    public Body Predict(float time)
    {
        Body b = body;
        b.position = transform.position;
        Advance(ref b, time);
        return b;
    }

    /// <summary>Adelanta una predicción otros 'time' segundos (más barato que volver a predecir desde el principio).</summary>
    public void Advance(ref Body b, float time)
    {
        const float step = 0.02f;
        for (float t = 0f; t < time - 1e-4f; t += step) Step(ref b, InputDirection * TargetSpeed, Config, Mathf.Min(step, time - t));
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
        }
        if (!hasLocomotion)
            Debug.LogWarning("PlayerMotor: el Animator es el antiguo y los pies patinarán. Ejecuta Fútbol > 5. Actualizar jugador.", this);
    }

    void FixedUpdate()
    {
        float dt = Time.fixedDeltaTime;
        PlayerMovementConfig c = Config;
        bool hasInput = wish.sqrMagnitude > 0.01f;
        InputDirection = hasInput ? wish.normalized : Vector3.zero;
        TargetSpeed = hasInput ? (sprint ? c.sprintSpeed : c.jogSpeed) * wish.magnitude : 0f;

        Vector3 before = body.velocity;
        body.position = transform.position;
        if (movementOverride)
        {
            body.reversing = false;
            body.velocity = Vector3.MoveTowards(body.velocity, overrideVelocity, c.acceleration * 1.5f * dt);
            if (overrideFacing.sqrMagnitude > 0.01f) body.yaw = Mathf.MoveTowardsAngle(body.yaw, Yaw(overrideFacing), c.turnSpeed * dt);
            body.position += body.velocity * dt;
        }
        else
        {
            Vector3 desired = guided ? guideVelocity : InputDirection * TargetSpeed;
            hasInput = desired.sqrMagnitude > 0.01f;   // corriendo hacia el balón no es frenar, aunque se haya soltado el stick
            Step(ref body, desired, c, dt);
        }
        guided = false;

        transform.SetPositionAndRotation(body.position, Quaternion.Euler(0f, body.yaw, 0f));
        smoothedAcceleration = Vector3.Lerp(smoothedAcceleration, (Velocity - before) / dt, 1f - Mathf.Exp(-dt / 0.06f));
        UpdateAnimator(c, hasInput, dt);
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
        bool wantsBrake = !movementOverride && (IsReversing || !hasInput);
        braking = wantsBrake && (braking ? speed > 0.2f : speed > BrakeAnimationSpeed);

        float blend = Mathf.Clamp01((speed - c.jogClipSpeed) / Mathf.Max(0.01f, c.runClipSpeed - c.jogClipSpeed));
        animator.SetFloat(RunBlendHash, blend);
        motionRate = MotionRate(c, speed, blend);
        cycleLength = Mathf.Lerp(c.jogClipLength, c.runClipLength, blend);
        animator.SetFloat(MotionRateHash, motionRate);
        animator.SetBool(MovingHash, speed > 0.4f || (hasInput && !movementOverride));
        animator.SetBool(BrakingHash, braking);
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
        if (layerIndex != 0 || movementOverride || Config.maxLean <= 0f) return;
        float amount = Mathf.Clamp01(smoothedAcceleration.magnitude / Mathf.Max(1f, Config.acceleration));
        if (amount < 0.02f) return;
        Quaternion lean = Quaternion.AngleAxis(Config.maxLean * amount, Vector3.Cross(Vector3.up, smoothedAcceleration.normalized));
        Vector3 pivot = transform.position;   // se inclina desde los pies, no desde la cadera
        animator.bodyPosition = pivot + lean * (animator.bodyPosition - pivot);
        animator.bodyRotation = lean * animator.bodyRotation;
    }
}
