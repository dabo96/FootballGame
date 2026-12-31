using System;
using UnityEngine;

/// <summary>
/// Pase y recepción. Comparte con la conducción todo el trabajo del pie (cuándo, con cuál y cómo llega): un pase es un
/// toque cuyo objetivo está en un compañero en lugar de en los propios pies.
/// </summary>
public partial class DribbleController
{
    const float KickLead = 0.2f, RunKickLead = 0.18f, KickBackswing = 0.3f, ComfortReach = 0.62f;
    const float MaxOpenBody = 65f;       // cuánto abre el cuerpo hacia la salida mientras espera el balón
    const float ShuffleSpeed = 3.2f;     // hasta esta velocidad se recoloca a pasos cortos, sin darle la espalda al balón
    const float MaxSidePass = 110f;      // hasta este ángulo respecto a su carrera pasa sin girar el cuerpo
    const float OrientedWindow = 0.8f;   // con el balón a menos de esto (s), pedir dirección prepara el control en vez de irse

    public struct KickReport
    {
        public bool valid, firstTime;
        public DribbleController receiver;
        public float distance, launchSpeed, travelTime, error;
        public string foot;
    }

    struct KickRequest { public Vector3 direction; public DribbleController receiver; public float power, expires; }

    [Tooltip("Ajustes de pase. Vacío = Resources/Ajustes/Pase")]
    public PassConfig passConfig;
    public PassConfig PassSettings => passConfig != null ? passConfig : passConfig = TuningAsset.Load<PassConfig>(PassConfig.AssetName);

    KickRequest kick;
    bool kickPending, kicking, clipKick, kickClipPending, receiving;
    const float KickClipLead = 0.3f;   // con cuánta antelación empieza el gesto del pase
    const float QuickKickLead = 0.06f; // si el balón ya está encima del pie, sale con el gesto corto
    const float MinPush = 1.5f;        // lo mínimo (m/s) que un pase acelera el balón
    Vector3 kickNormal;
    float kickedAt = -10f, kickSide;
    Vector3 kickHeading;   // carrera con la que se planificó el pase: se mantiene hasta golpear
    KickReport lastKick;

    public bool Owns => owned;
    public Vector3 BallVelocity => ball != null ? Flat(ball.CurrentState.velocity) : Vector3.zero;
    /// <summary>Tiene un pase pedido que todavía no ha dado.</summary>
    public bool KickPending => kickPending;
    /// <summary>Está dando el pase: armando la pierna, golpeando o acompañando.</summary>
    public bool IsKicking => touching && kicking;
    /// <summary>Le viene un pase o un balón que va a controlar.</summary>
    public bool ExpectsBall => !owned && (receiving || (ball != null && ball.intendedReceiver == transform));
    public KickReport LastKick => lastKick;
    public event Action<KickReport> Kicked;

    /// <summary>Pide un pase. Si aún no tiene el balón a mano, se recuerda durante 'patience' segundos y sale al primer
    /// toque. Con receptor, la fuerza y la dirección se ajustan a él; sin receptor, sale hacia 'direction'.</summary>
    public void RequestKick(Vector3 direction, DribbleController receiver, float power, float patience)
    {
        kick = new KickRequest { direction = Flat(direction).normalized, receiver = receiver, power = Mathf.Clamp01(power), expires = Time.fixedTime + patience };
        kickPending = true;
    }

    public void CancelKick() => kickPending = false;

    /// <summary>Devuelve si hay un pase pedido que falta planificar.</summary>
    bool UpdateKickRequest(float now)
    {
        if (!kickPending) return false;
        if (touching && kicking) return false;
        if (now > kick.expires) { kickPending = false; return false; }
        if (motor.InputDirection.sqrMagnitude < 0.01f) motor.LookAt(kick.receiver != null ? kick.receiver.transform.position - transform.position : kick.direction);
        return true;
    }

    // ───────────────────────────── Pase ─────────────────────────────

    /// <summary>Hacia dónde va a salir el pase pedido.</summary>
    Vector3 KickDirection => kick.receiver != null ? Flat(kick.receiver.transform.position - transform.position).normalized : kick.direction;

    /// <summary>Para pasar de lado se usa la pierna contraria, que golpea con el interior. False si va más o menos de frente.</summary>
    bool SideFoot(Vector3 forward, out Foot side)
    {
        float angle = Vector3.SignedAngle(forward, KickDirection, Vector3.up);
        side = angle < 0f ? Foot.Derecho : Foot.Izquierdo;
        return Mathf.Abs(angle) > 35f;
    }

    /// <summary>Velocidad del pie para que el balón llegue al destino con la velocidad de pase buscada.</summary>
    Vector3 SolveKick(BallPhysics.State s, float lead, float M, float e, float mu, out Vector3 n)
    {
        PassConfig c = PassSettings;
        Vector3 target, dir = kick.direction;
        float arrival, time = 0.8f;
        if (kick.receiver != null)
        {
            arrival = Mathf.Lerp(c.minArrivalSpeed, c.maxArrivalSpeed, kick.power);
            target = kick.receiver.transform.position;
        }
        else
        {
            arrival = 1.5f;
            target = s.position + dir * Mathf.Lerp(c.minFreeDistance, c.maxFreeDistance, kick.power);
        }

        float launch = 10f, distance = 0f;
        for (int pass = 0; pass < 3; pass++)
        {
            // Al espacio donde estará el receptor cuando llegue el balón, un poco por delante de él
            if (kick.receiver != null)
            {
                target = kick.receiver.motor.Predict(Mathf.Min(1.5f, lead + time)).position;
                target -= Flat(target - s.position).normalized * 0.4f;
            }
            Vector3 path = Flat(target - s.position);
            distance = path.magnitude;
            if (distance > 0.3f) dir = path / distance;

            float low = 2f, high = c.maxLaunchSpeed;
            for (int i = 0; i < 9; i++)
            {
                launch = 0.5f * (low + high);
                if (SpeedAt(s, dir, launch, distance, M, e, mu, out time) < arrival) low = launch; else high = launch;
            }
            if (kick.receiver == null) break;
        }
        // Un pase siempre empuja el balón: si ya rueda hacia allí casi a esa velocidad, sale un poco más fuerte
        launch = Mathf.Max(launch, Vector3.Dot(Flat(s.velocity), dir) + MinPush);

        lastKick = new KickReport { receiver = kick.receiver, distance = distance, launchSpeed = launch, travelTime = time, foot = FootName(foot) };
        Vector3 change = dir * launch - Flat(s.velocity);
        n = change.sqrMagnitude > 1e-4f ? change.normalized : dir;
        return SolveImmediate(s, n, dir * launch, M, e, mu);
    }

    /// <summary>Velocidad con la que el balón pasa por 'distance' si sale a 'launch' (0 si se para antes) y cuánto tarda.</summary>
    float SpeedAt(BallPhysics.State s, Vector3 dir, float launch, float distance, float M, float e, float mu, out float time)
    {
        Vector3 start = s.position, change = dir * launch - Flat(s.velocity);
        Vector3 n = change.sqrMagnitude > 1e-4f ? change.normalized : dir;
        ball.ResolveContact(ref s, n, SolveImmediate(s, n, dir * launch, M, e, mu), 1f / M, e, mu, 0f);
        const float h = 0.005f;
        for (time = 0f; time < 5f; time += h)
        {
            ball.Integrate(ref s, h);
            float speed = Flat(s.velocity).magnitude;
            if (Vector3.Dot(s.position - start, dir) >= distance) return speed;
            if (speed < 0.1f) return 0f;
        }
        return 0f;
    }

    void StrikeKick(BallPhysics.State s, BallSurface fs, float now)
    {
        PassConfig c = PassSettings;
        float e = fs.restitution, M = Mathf.Max(0.1f, fs.effectiveMass);
        Vector3 u = SolveKick(s, 0f, M, e, fs.friction, out Vector3 n);

        // Error humano en el gesto: crece corriendo, al pasar de lado, de primera y con la pierna menos hábil
        bool firstTime = !owned;
        float difficulty = 1f + 0.6f * motor.Velocity.magnitude / 8f
                         + 0.6f * Mathf.Clamp01((Vector3.Angle(motor.Facing, n) - 30f) / 90f)
                         + (firstTime ? 0.08f * Flat(s.velocity - motor.Velocity).magnitude : 0f);
        if (foot != preferredFoot) difficulty *= c.weakFootFactor;
        float angle = Gauss() * c.angleError * difficulty;
        Quaternion error = Quaternion.AngleAxis(angle, Vector3.up);
        n = error * n;
        u = error * u * (1f + Gauss() * c.speedError * difficulty);

        Vector3 J = ball.Strike(n, u, M, e, fs.friction, transform);
        report.contacted = J != Vector3.zero;
        if (!report.contacted) { EndTouch(); return; }   // no llegó a empujarlo: sigue pedido
        kickPending = false;

        owned = missed = false;
        kickedAt = now;
        changedSince = -1f;
        if (kick.receiver != null) ball.intendedReceiver = kick.receiver.transform;
        lastKick.valid = true;
        lastKick.firstTime = firstTime;
        lastKick.error = angle;
        TouchApplied?.Invoke(report.description, s.position - n * ball.radius, J, u);
        Kicked?.Invoke(lastKick);
    }

    /// <summary>El pase empezado se completa sin dejar de correr. De lado no hace falta girarse; hacia atrás abre el cuerpo
    /// lo justo para que el pase salga de lado.</summary>
    void RunThroughKick()
    {
        if (!struck) kickSide = Vector3.SignedAngle(kickHeading, KickDirection, Vector3.up);
        if (Mathf.Abs(kickSide) > MaxSidePass)
            motor.Carry(kickHeading, Quaternion.AngleAxis(kickSide - Mathf.Sign(kickSide) * MaxSidePass, Vector3.up) * kickHeading);
        else if (!struck) motor.Guide(kickHeading);
    }

    // ───────────────────────────── Recepción ─────────────────────────────

    /// <summary>El balón no es suyo y se le acerca con cierta velocidad.</summary>
    bool IsIncoming(BallPhysics.State s)
    {
        if (owned) return false;
        Vector3 rel = Flat(s.position - transform.position);
        float distance = rel.magnitude;
        if (distance < 0.05f) return true;
        return -Vector3.Dot(Flat(s.velocity) - motor.Velocity, rel / distance) > 3f && Flat(s.velocity).magnitude > 1.5f;
    }

    /// <summary>
    /// Se coloca en la trayectoria de un balón que viene hacia él (o que es un pase para él) y lo encara. Si el balón está
    /// por llegar, la dirección pedida no lo aparta: será la del primer toque. Con sprint sí se va, dejándolo pasar.
    /// Devuelve si se está ocupando del balón.
    /// </summary>
    bool ReceiveIncoming()
    {
        if (motor.movementOverride || motor.WantsSprint) return false;
        bool directed = motor.InputDirection.sqrMagnitude > 0.01f;
        BallPhysics.State s = ball.CurrentState;
        bool mine = ball.intendedReceiver == transform;
        if (ball.intendedReceiver != null && !mine) return false;
        Vector3 v = Flat(s.velocity), rel = Flat(s.position - transform.position);
        float speed = v.magnitude;
        if (!mine && (speed < 1.5f || Vector3.Dot(v, rel) > 0f || ball.LastTouch == transform)) return false;

        // Punto de la trayectoria más cercano al que llega a tiempo
        float jog = motor.Config.jogSpeed, best = float.MaxValue, bestTime = 0f;
        Vector3 spot = s.position;
        const float h = 0.01f;
        for (float t = 0f; t < 2.5f; t += h)
        {
            ball.Integrate(ref s, h);
            Vector3 there = Flat(s.position - transform.position);
            float needed = Mathf.Max(0f, there.magnitude - 0.45f);
            float cost = needed + (needed > jog * Mathf.Max(0f, t - 0.15f) ? 10f : 0f);   // si no llega a tiempo, solo como último recurso
            if (cost < best) { best = cost; bestTime = t; spot = s.position; }
            if (Flat(s.velocity).magnitude < 0.3f) break;
        }
        if (!mine && best > PassSettings.receiveRange) return false;
        if (directed && (bestTime > OrientedWindow || best >= 10f)) return false;   // aún falta: puede seguir moviéndose

        // El punto más cercano queda de lado: basta con cruzarse en la trayectoria y esperar. Si el balón se va a parar
        // antes de llegar, sale a buscarlo y se detiene justo delante
        Vector3 step = Flat(spot - transform.position);
        Vector3 travel = speed > 0.5f ? v / speed : -rel.normalized;
        if (Vector3.Dot(step, travel) < -0.3f) step -= step.normalized * Mathf.Min(step.magnitude, 0.42f);
        // Mira al balón, y si ya se pidió una salida, con el cuerpo abierto hacia ella
        Vector3 facing = rel;
        if (directed)
        {
            float open = Mathf.Clamp(Vector3.SignedAngle(rel, motor.InputDirection, Vector3.up), -MaxOpenBody, MaxOpenBody);
            facing = Quaternion.AngleAxis(open, Vector3.up) * rel;
        }
        if (step.magnitude < 0.08f) { motor.Shuffle(Vector3.zero, facing); return true; }
        float pace = Mathf.Min(motor.Config.sprintSpeed, Mathf.Max(step.magnitude / Mathf.Max(0.12f, bestTime * 0.7f), Mathf.Min(1.5f, step.magnitude * 8f)));
        if (pace <= ShuffleSpeed) motor.Shuffle(step.normalized * pace, facing);
        else motor.Guide(step.normalized * pace);
        return true;
    }
}
