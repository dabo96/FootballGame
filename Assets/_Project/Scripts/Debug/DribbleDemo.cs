using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif

/// <summary>
/// Demo de conducción. Mueve un jugador por la cancha y deja que el balón reaccione a los contactos.
///  - Sin personaje: cápsula con un pie virtual que da toques físicos (impulsos en el punto de contacto).
///  - Con personaje animado (Fútbol > 4. Configurar jugador animado): el balón reacciona a los huesos reales
///    del cuerpo (pies, espinillas, muslos, cadera, pecho, cabeza) según cómo se mueven en la animación.
/// Cada contacto queda registrado: parte del cuerpo, velocidad del segmento, ángulo de impacto, impulso y
/// cómo salió el balón. La traza del balón se colorea según desliza, rueda o vuela.
///
/// Controles: WASD mover · Shift sprint · M cámara lenta · I control con intención · J toque largo · K pase raso · L parar
///            T toques asistidos (pie virtual) · R reiniciar · C limpiar
/// </summary>
public class DribbleDemo : MonoBehaviour
{
    public const string GaitParameter = "Gait";

    public enum BallMotion { Detenido, Deslizando, Rodando, EnElAire }

    [System.Serializable]
    public class PitchCondition
    {
        public string name = "Cancha";
        [Tooltip("Fricción de deslizamiento balón–césped")] public float friction = 0.5f;
        [Tooltip("Resistencia a la rodadura")] public float rollingResistance = 0.1f;
        [Range(0f, 1f)] public float restitution = 0.65f;

        public PitchCondition() { }
        public PitchCondition(string name, float friction, float rolling, float restitution)
        { this.name = name; this.friction = friction; rollingResistance = rolling; this.restitution = restitution; }
    }

    public BallPhysics ball;
    [Tooltip("Personaje Humanoid configurado con Fútbol > 4. Si está vacío, se usa una cápsula")]
    public Animator character;

    [Header("Jugador")]
    [Tooltip("Velocidad de trote (m/s). Con personaje: ajústala hasta que los pies no patinen")]
    public float jogSpeed = 5f;
    [Tooltip("Velocidad de carrera (m/s)")]
    public float sprintSpeed = 8f;
    public float acceleration = 10f;
    public float turnSpeed = 540f;
    public float bodyRadius = 0.25f;
    [Tooltip("Distancia horizontal máxima del jugador al balón para los toques asistidos")]
    public float reach = 0.8f;

    [Header("Control con intención (personaje)")]
    [Tooltip("Añade un DribbleController al personaje: planifica toques y mueve el pie con IK")]
    public bool intentionalControl = true;

    [Header("Toques asistidos (pie virtual)")]
    public bool autoDribble = true;
    [Tooltip("Velocidad del pie en cada toque de conducción, relativa a la del jugador")]
    public float touchFactor = 1.6f;
    public float touchCooldown = 0.3f;
    public float longTouchExtra = 7f;
    public float passFootSpeed = 12f;
    public float footMass = 2f;
    [Range(0f, 1f)] public float footRestitution = 0.4f;
    public float footFriction = 0.6f;

    [Header("Cancha (valores aproximados, para calibrar)")]
    public PitchCondition[] conditions =
    {
        new PitchCondition("Normal",       0.50f, 0.10f, 0.65f),
        new PitchCondition("Seca y corta", 0.50f, 0.07f, 0.72f),
        new PitchCondition("Mojada",       0.30f, 0.06f, 0.55f),
        new PitchCondition("Césped alto",  0.60f, 0.18f, 0.50f),
    };
    public int conditionIndex = 0;

    [Header("Visualización")]
    [Range(0.05f, 1f)] public float slowMotionScale = 0.25f;
    [Min(1)] public int maxContactMarkers = 15;

    static readonly Color SlideColor = new Color(1f, 0.45f, 0.15f);
    static readonly Color RollColor = new Color(0.25f, 1f, 0.35f);
    static readonly Color AirColor = new Color(0.3f, 0.75f, 1f);
    static readonly int GaitHash = Animator.StringToHash(GaitParameter);

    // Jugador
    Transform player, footVisual;
    Vector3 playerVelocity, facing = Vector3.forward;
    readonly Vector3 footRest = new Vector3(0.15f, 0.05f, 0.1f);
    Vector3 footContact;
    float footAnim = 1f, lastTouch = -10f;
    bool HasCharacter => character != null;
    DribbleController dribble;
    static readonly string[] ModeNames = { "Planificado", "Físico puro" };
    static readonly string[] PreferredFootNames = { "Conduce con la derecha", "Con la izquierda" };

    /// <summary>Velocidad actual del jugador (m/s, mundo).</summary>
    public Vector3 PlayerVelocity => playerVelocity;
    /// <summary>Dirección pedida por el jugador (unitaria) o cero si no hay entrada.</summary>
    public Vector3 InputDirection { get; private set; }
    /// <summary>Velocidad objetivo del jugador según la entrada (0 si no hay entrada).</summary>
    public float TargetSpeed { get; private set; }

    /// <summary>
    /// Control externo del desplazamiento (lo usa el ShotController): mientras está activo, el jugador va a
    /// OverrideVelocity y mira hacia OverrideFacing en lugar de seguir el teclado.
    /// </summary>
    [System.NonSerialized] public bool movementOverride;
    [System.NonSerialized] public Vector3 overrideVelocity, overrideFacing;
    public Vector3 Facing => facing;
    public float SprintSpeed => sprintSpeed;

    // Entrada
    Vector2 moveInput;
    bool sprint, wantLong, wantPass, wantStop, slowMotion;

    // Traza
    class Segment { public LineRenderer line; public readonly List<Vector3> points = new List<Vector3>(); public BallMotion motion; }
    readonly List<Segment> segments = new List<Segment>();
    Segment segment;
    const int MaxSegments = 300;

    // Contactos del cuerpo
    class Contact
    {
        public Collider collider;
        public string part;
        public Color color;
        public float time, segmentSpeed, angle, ballSpeed, ballSpin;
        public Vector3 point, impulse;
        public GameObject marker;
        public LineRenderer arrow;
    }
    readonly List<Contact> contacts = new List<Contact>();
    int playerMask;

    // Estado y estadísticas
    Material lineMaterial;
    BallMotion motion;
    float slideDist, rollDist, airDist;
    Vector3 lastBallPos;
    string lastAction = "—";
    string[] conditionNames;
    Vector2 scroll;

    // ───────────────────────────── Ciclo de vida ─────────────────────────────

    void Start()
    {
        Shader shader = Shader.Find("Sprites/Default");
        if (shader == null) shader = Shader.Find("Universal Render Pipeline/Unlit");
        lineMaterial = new Material(shader);
        playerMask = LayerMask.GetMask("Player");

        if (HasCharacter)
        {
            player = character.transform;
            character.applyRootMotion = false;
            facing = Vector3.ProjectOnPlane(player.forward, Vector3.up).normalized;
            if (facing.sqrMagnitude < 0.5f) facing = Vector3.forward;
        }
        else BuildCapsulePlayer();

        if (HasCharacter && intentionalControl)
        {
            dribble = character.GetComponent<DribbleController>();
            if (dribble == null) dribble = character.gameObject.AddComponent<DribbleController>();
            dribble.ball = ball;
            dribble.demo = this;
            autoDribble = false;

            var shot = character.GetComponent<ShotController>();
            if (shot == null) shot = character.gameObject.AddComponent<ShotController>();
            shot.ball = ball;
            shot.demo = this;
            shot.dribble = dribble;
        }

        var cam = Camera.main != null ? Camera.main.GetComponent<BallCamera>() : null;
        if (cam != null)
        {
            cam.target = player;
            if (HasCharacter) cam.offset = new Vector3(0f, 3.5f, -6f);
        }

        conditionNames = new string[conditions.Length];
        for (int i = 0; i < conditions.Length; i++) conditionNames[i] = conditions[i].name;
        ApplyCondition(Mathf.Clamp(conditionIndex, 0, conditions.Length - 1));

        ball.Touched += OnBallTouched;
        ResetBall();
    }

    void OnDestroy()
    {
        if (ball != null) ball.Touched -= OnBallTouched;
        Time.timeScale = 1f;
    }

    void BuildCapsulePlayer()
    {
        player = new GameObject("JugadorVirtual").transform;
        player.position = new Vector3(transform.position.x, ball.groundHeight, transform.position.z);

        var body = GameObject.CreatePrimitive(PrimitiveType.Capsule);
        Destroy(body.GetComponent<Collider>());
        body.name = "Cuerpo";
        body.transform.SetParent(player, false);
        body.transform.localPosition = new Vector3(0f, 0.9f, 0f);
        body.transform.localScale = new Vector3(bodyRadius * 2f, 0.9f, bodyRadius * 2f);
        body.GetComponent<Renderer>().material.color = new Color(0.2f, 0.35f, 0.9f);

        var nose = GameObject.CreatePrimitive(PrimitiveType.Cube);
        Destroy(nose.GetComponent<Collider>());
        nose.transform.SetParent(player, false);
        nose.transform.localPosition = new Vector3(0f, 1.55f, bodyRadius);
        nose.transform.localScale = new Vector3(0.12f, 0.08f, 0.12f);
        nose.GetComponent<Renderer>().material.color = Color.white;

        var foot = GameObject.CreatePrimitive(PrimitiveType.Cube);
        Destroy(foot.GetComponent<Collider>());
        foot.name = "Pie";
        footVisual = foot.transform;
        footVisual.SetParent(player, false);
        footVisual.localPosition = footRest;
        footVisual.localScale = new Vector3(0.1f, 0.07f, 0.26f);
        foot.GetComponent<Renderer>().material.color = new Color(0.1f, 0.1f, 0.1f);
    }

    void Update()
    {
        if (ball == null || player == null) return;
        ReadInput();
        Time.timeScale = slowMotion ? slowMotionScale : 1f;

        if (!HasCharacter) BodyContact();
        if (autoDribble) TryDribbleTouch();
        if (wantLong) TryLongTouch();
        if (wantPass) TryPass();
        if (wantStop) TryStop();
        AnimateFoot(Time.deltaTime);

        BallPhysics.State s = ball.CurrentState;
        motion = Classify(s);
        TrackStats(s);
        UpdateTrail(s);
    }

    // El jugador se mueve en el paso de física para que la velocidad de sus huesos sea coherente con el balón
    void FixedUpdate()
    {
        if (player == null) return;
        float dt = Time.fixedDeltaTime;
        MovePlayer(dt);
        if (HasCharacter) character.SetFloat(GaitHash, Gait(playerVelocity.magnitude), 0.1f, dt);
    }

    float Gait(float speed) =>
        speed <= jogSpeed ? speed / Mathf.Max(0.01f, jogSpeed)
                          : 1f + Mathf.Clamp01((speed - jogSpeed) / Mathf.Max(0.01f, sprintSpeed - jogSpeed));

    void ReadInput()
    {
        wantLong = wantPass = wantStop = false;
#if ENABLE_INPUT_SYSTEM
        Keyboard kb = Keyboard.current;
        if (kb == null) { moveInput = Vector2.zero; return; }
        moveInput = new Vector2((kb.dKey.isPressed ? 1f : 0f) - (kb.aKey.isPressed ? 1f : 0f),
                                (kb.wKey.isPressed ? 1f : 0f) - (kb.sKey.isPressed ? 1f : 0f));
        sprint = kb.leftShiftKey.isPressed;
        wantLong = kb.jKey.wasPressedThisFrame;
        wantPass = kb.kKey.wasPressedThisFrame;
        wantStop = kb.lKey.wasPressedThisFrame;
        if (kb.mKey.wasPressedThisFrame) slowMotion = !slowMotion;
        if (kb.iKey.wasPressedThisFrame && dribble != null) dribble.controlEnabled = !dribble.controlEnabled;
        if (kb.tKey.wasPressedThisFrame) autoDribble = !autoDribble;
        if (kb.rKey.wasPressedThisFrame) ResetBall();
        if (kb.cKey.wasPressedThisFrame) ClearAll();
#elif ENABLE_LEGACY_INPUT_MANAGER
        moveInput = new Vector2((Input.GetKey(KeyCode.D) ? 1f : 0f) - (Input.GetKey(KeyCode.A) ? 1f : 0f),
                                (Input.GetKey(KeyCode.W) ? 1f : 0f) - (Input.GetKey(KeyCode.S) ? 1f : 0f));
        sprint = Input.GetKey(KeyCode.LeftShift);
        wantLong = Input.GetKeyDown(KeyCode.J);
        wantPass = Input.GetKeyDown(KeyCode.K);
        wantStop = Input.GetKeyDown(KeyCode.L);
        if (Input.GetKeyDown(KeyCode.M)) slowMotion = !slowMotion;
        if (Input.GetKeyDown(KeyCode.I) && dribble != null) dribble.controlEnabled = !dribble.controlEnabled;
        if (Input.GetKeyDown(KeyCode.T)) autoDribble = !autoDribble;
        if (Input.GetKeyDown(KeyCode.R)) ResetBall();
        if (Input.GetKeyDown(KeyCode.C)) ClearAll();
#endif
    }

    void MovePlayer(float dt)
    {
        Vector3 wish = new Vector3(moveInput.x, 0f, moveInput.y);
        if (wish.sqrMagnitude > 1f) wish.Normalize();
        float target = sprint ? sprintSpeed : jogSpeed;
        bool hasInput = wish.sqrMagnitude > 0.01f;
        InputDirection = hasInput ? wish.normalized : Vector3.zero;
        TargetSpeed = hasInput ? target : 0f;
        if (movementOverride)
        {
            // El tiro decide dónde colocarse: se frena y se acomoda junto al balón (con un límite de aceleración realista)
            playerVelocity = Vector3.MoveTowards(playerVelocity, overrideVelocity, acceleration * 1.5f * dt);
            if (overrideFacing.sqrMagnitude > 0.01f)
            {
                facing = Vector3.RotateTowards(facing, overrideFacing.normalized, turnSpeed * Mathf.Deg2Rad * dt, 0f);
                player.rotation = Quaternion.LookRotation(facing, Vector3.up);
            }
            player.position += playerVelocity * dt;
            return;
        }

        playerVelocity = Vector3.MoveTowards(playerVelocity, wish * target, acceleration * dt);
        player.position += playerVelocity * dt;

        if (wish.sqrMagnitude > 0.01f)
        {
            facing = Vector3.RotateTowards(facing, wish.normalized, turnSpeed * Mathf.Deg2Rad * dt, 0f);
            player.rotation = Quaternion.LookRotation(facing, Vector3.up);
        }
    }

    // ───────────────────────────── Toques asistidos ─────────────────────────────

    bool BallInReach(float maxDistance, out Vector3 toBall)
    {
        Vector3 p = ball.CurrentState.position;
        toBall = p - player.position;
        toBall.y = 0f;
        float height = p.y - ball.groundHeight - ball.radius;
        return toBall.magnitude < maxDistance && height < 0.3f;
    }

    void TryDribbleTouch()
    {
        if (Time.time - lastTouch < touchCooldown) return;
        float speed = playerVelocity.magnitude;
        if (speed < 0.5f || !BallInReach(reach, out Vector3 toBall)) return;

        Vector3 dir = playerVelocity / speed;
        if (Vector3.Dot(toBall.normalized, dir) < 0.5f) return;
        Vector3 bv = ball.CurrentState.velocity; bv.y = 0f;
        if (Vector3.Dot(bv, dir) > speed * 1.15f) return;

        VirtualStrike(dir, dir * speed * touchFactor, footRestitution, footFriction, footMass, "Toque de conducción");
    }

    void TryLongTouch()
    {
        if (!BallInReach(reach, out Vector3 toBall) || Vector3.Dot(toBall.normalized, facing) < 0f) return;
        VirtualStrike(facing, facing * (playerVelocity.magnitude + longTouchExtra), footRestitution, footFriction, footMass, "Toque largo");
    }

    void TryPass()
    {
        if (!BallInReach(reach, out Vector3 toBall) || Vector3.Dot(toBall.normalized, facing) < 0f) return;
        VirtualStrike(facing, facing * passFootSpeed, 0.45f, 0.7f, footMass, "Pase raso");
    }

    void TryStop()
    {
        if (!BallInReach(reach * 1.5f, out _)) return;
        Vector3 v = ball.CurrentState.velocity; v.y = 0f;
        if (v.magnitude < 0.2f) return;
        Vector3 dir = v.normalized;
        VirtualStrike(-dir, dir * 0.3f, 0.1f, 0.6f, 3f, "Parada");
    }

    void VirtualStrike(Vector3 normal, Vector3 footVelocity, float e, float mu, float mass, string action)
    {
        ball.Strike(normal, footVelocity, mass, e, mu);
        lastTouch = Time.time;
        footContact = ball.CurrentState.position - normal * ball.radius;
        footAnim = 0f;
        lastAction = action + " (pie virtual)";
        slideDist = rollDist = airDist = 0f;
    }

    void BodyContact()
    {
        Vector3 d = ball.CurrentState.position - player.position;
        if (d.y > 1.8f) return;
        d.y = 0f;
        float dist = d.magnitude;
        if (dist > 1e-4f && dist < bodyRadius + ball.radius)
            ball.Strike(d / dist, playerVelocity, 75f, 0.2f, 0.3f);
    }

    void AnimateFoot(float dt)
    {
        if (footVisual == null) return;
        footAnim = Mathf.Min(1f, footAnim + dt / 0.2f);
        Vector3 rest = player.TransformPoint(footRest);
        footVisual.position = Vector3.Lerp(footContact, rest, Mathf.SmoothStep(0f, 1f, footAnim));
    }

    // ───────────────────────────── Contactos reales del cuerpo ─────────────────────────────

    void OnBallTouched(Collider c, Vector3 point, Vector3 impulse)
    {
        if (c == null || ((1 << c.gameObject.layer) & playerMask) == 0) return;
        string part = c.gameObject.name.StartsWith("Contacto_") ? c.gameObject.name.Substring(9) : c.gameObject.name;
        var surface = c.GetComponent<BallSurface>();
        AddContact(c, part, point, impulse, surface != null ? surface.LinearVelocity : Vector3.zero);
    }

    /// <summary>Registra un toque aplicado por código (p. ej. el modo planificado del DribbleController).</summary>
    public void RegisterTouch(string part, Vector3 point, Vector3 impulse, Vector3 segmentVelocity) =>
        AddContact(null, part, point, impulse, segmentVelocity);

    void AddContact(Collider c, string part, Vector3 point, Vector3 impulse, Vector3 segmentVelocity)
    {
        float now = Time.time;
        BallPhysics.State s = ball.CurrentState;
        Contact last = contacts.Count > 0 ? contacts[contacts.Count - 1] : null;

        if (c != null && last != null && last.collider == c && now - last.time < 0.15f)
        {
            last.impulse += impulse;   // mismo contacto repartido en varios subpasos
            last.time = now;
        }
        else
        {
            if (impulse.magnitude < 0.02f) return;   // roces insignificantes
            Vector3 normal = (s.position - point).normalized;
            last = new Contact
            {
                collider = c,
                part = part,
                color = PartColor(part),
                time = now,
                point = point,
                impulse = impulse,
                segmentSpeed = segmentVelocity.magnitude,
                angle = segmentVelocity.sqrMagnitude > 0.01f ? Vector3.Angle(segmentVelocity, normal) : 0f
            };
            CreateMarker(last);
            contacts.Add(last);
            while (contacts.Count > maxContactMarkers) RemoveContact(0);

            lastAction = part;
            slideDist = rollDist = airDist = 0f;
        }

        last.ballSpeed = s.velocity.magnitude;
        last.ballSpin = s.angularVelocity.magnitude / (2f * Mathf.PI);
        UpdateArrow(last);
    }

    void CreateMarker(Contact k)
    {
        k.marker = GameObject.CreatePrimitive(PrimitiveType.Sphere);
        Destroy(k.marker.GetComponent<Collider>());
        k.marker.name = "Contacto";
        k.marker.transform.SetParent(transform, false);
        k.marker.transform.position = k.point;
        k.marker.transform.localScale = Vector3.one * 0.04f;
        var r = k.marker.GetComponent<Renderer>();
        r.material = new Material(lineMaterial) { color = k.color };
        r.shadowCastingMode = ShadowCastingMode.Off;

        k.arrow = NewLine("Impulso", k.color, 1f);
        k.arrow.widthCurve = new AnimationCurve(new Keyframe(0f, 0.025f), new Keyframe(1f, 0.004f));
        k.arrow.positionCount = 2;
    }

    void UpdateArrow(Contact k)
    {
        if (k.arrow == null) return;
        float j = k.impulse.magnitude;
        k.arrow.SetPosition(0, k.point);
        k.arrow.SetPosition(1, k.point + (j > 1e-5f ? k.impulse / j : Vector3.up) * (0.15f + j * 0.15f));
    }

    void RemoveContact(int index)
    {
        Contact k = contacts[index];
        if (k.marker != null) Destroy(k.marker);
        if (k.arrow != null) Destroy(k.arrow.gameObject);
        contacts.RemoveAt(index);
    }

    static Color PartColor(string part)
    {
        if (part.StartsWith("Pie") || part.StartsWith("Empeine")) return new Color(1f, 0.55f, 0.1f);
        if (part.StartsWith("Espinilla")) return new Color(1f, 0.9f, 0.2f);
        if (part.StartsWith("Muslo")) return new Color(1f, 0.35f, 0.8f);
        if (part.StartsWith("Cabeza")) return Color.white;
        return new Color(0.3f, 0.9f, 1f);   // cadera, pecho
    }

    static string AngleText(float angle) =>
        angle < 25f ? "de lleno" : angle < 55f ? "semirrozado" : "rozado";

    // ───────────────────────────── Balón y cancha ─────────────────────────────

    public void ResetBall()
    {
        Vector3 p = player.position + facing * 0.8f;
        ball.Teleport(new Vector3(p.x, ball.groundHeight + ball.radius, p.z));
        lastBallPos = ball.CurrentState.position;
        slideDist = rollDist = airDist = 0f;
        segment = null;
    }

    void ApplyCondition(int index)
    {
        conditionIndex = index;
        PitchCondition c = conditions[index];
        ball.grassFriction = c.friction;
        ball.rollingResistance = c.rollingResistance;
        ball.grassRestitution = c.restitution;
    }

    BallMotion Classify(BallPhysics.State s)
    {
        bool still = s.velocity.sqrMagnitude < 0.0025f;
        if (!s.grounded) return still ? BallMotion.Detenido : BallMotion.EnElAire;
        if (still) return BallMotion.Detenido;
        return SlipSpeed(s) > 0.05f ? BallMotion.Deslizando : BallMotion.Rodando;
    }

    /// <summary>Velocidad del punto de contacto con el césped: 0 = rodadura pura.</summary>
    float SlipSpeed(BallPhysics.State s)
    {
        Vector3 vc = s.velocity + Vector3.Cross(s.angularVelocity, -ball.radius * Vector3.up);
        vc.y = 0f;
        return vc.magnitude;
    }

    void TrackStats(BallPhysics.State s)
    {
        Vector3 delta = s.position - lastBallPos; delta.y = 0f;
        float d = delta.magnitude;
        lastBallPos = s.position;
        if (d > 5f) return;
        switch (motion)
        {
            case BallMotion.Deslizando: slideDist += d; break;
            case BallMotion.Rodando: rollDist += d; break;
            case BallMotion.EnElAire: airDist += d; break;
        }
    }

    void UpdateTrail(BallPhysics.State s)
    {
        if (motion == BallMotion.Detenido) { segment = null; return; }
        Vector3 p = s.position + Vector3.up * (0.02f - ball.radius);

        if (segment == null || segment.motion != motion)
        {
            Vector3 start = segment != null ? segment.points[segment.points.Count - 1] : p;
            segment = NewSegment(motion);
            segment.points.Add(start);
            segment.line.positionCount = 1;
            segment.line.SetPosition(0, start);
        }

        Vector3 last = segment.points[segment.points.Count - 1];
        if ((p - last).sqrMagnitude < 0.0025f) return;
        segment.points.Add(p);
        segment.line.positionCount = segment.points.Count;
        segment.line.SetPosition(segment.points.Count - 1, p);
    }

    Segment NewSegment(BallMotion m)
    {
        var seg = new Segment { line = NewLine("Traza_" + m, MotionColor(m), 0.06f), motion = m };
        segments.Add(seg);
        while (segments.Count > MaxSegments)
        {
            Destroy(segments[0].line.gameObject);
            segments.RemoveAt(0);
        }
        return seg;
    }

    LineRenderer NewLine(string name, Color color, float width)
    {
        var go = new GameObject(name);
        go.transform.SetParent(transform, false);
        var lr = go.AddComponent<LineRenderer>();
        lr.sharedMaterial = lineMaterial;
        lr.useWorldSpace = true;
        lr.widthMultiplier = width;
        lr.startColor = lr.endColor = color;
        lr.numCapVertices = 2;
        lr.shadowCastingMode = ShadowCastingMode.Off;
        lr.receiveShadows = false;
        lr.positionCount = 0;
        return lr;
    }

    public void ClearAll()
    {
        foreach (Segment s in segments) Destroy(s.line.gameObject);
        segments.Clear();
        segment = null;
        while (contacts.Count > 0) RemoveContact(0);
    }

    static Color MotionColor(BallMotion m) =>
        m == BallMotion.Deslizando ? SlideColor : m == BallMotion.Rodando ? RollColor : m == BallMotion.EnElAire ? AirColor : Color.gray;

    static string MotionName(BallMotion m) =>
        m == BallMotion.Deslizando ? "Deslizando" : m == BallMotion.Rodando ? "Rodando" : m == BallMotion.EnElAire ? "En el aire" : "Detenido";

    // ───────────────────────────── Interfaz ─────────────────────────────

    void OnGUI()
    {
        if (ball == null || conditionNames == null) return;
        BallPhysics.State s = ball.CurrentState;

        GUILayout.BeginArea(new Rect(10, 10, 340, Screen.height - 20), GUI.skin.box);

        GUILayout.BeginHorizontal();
        if (GUILayout.Button("Reiniciar [R]", GUILayout.Height(26))) ResetBall();
        if (GUILayout.Button("Limpiar [C]", GUILayout.Height(26))) ClearAll();
        slowMotion = GUILayout.Toggle(slowMotion, " Lenta [M]", GUI.skin.button, GUILayout.Height(26));
        GUILayout.EndHorizontal();

        scroll = GUILayout.BeginScrollView(scroll);

        GUILayout.BeginHorizontal();
        Swatch(MotionColor(motion));
        GUILayout.Label($"Balón: {MotionName(motion)}");
        GUILayout.EndHorizontal();
        GUILayout.Label($"Velocidad: {s.velocity.magnitude * 3.6f:F1} km/h   Giro: {s.angularVelocity.magnitude / (2f * Mathf.PI):F1} rev/s");
        GUILayout.Label($"Deslizamiento en el contacto: {(s.grounded ? SlipSpeed(s) : 0f):F2} m/s");
        GUILayout.Label($"Jugador: {playerVelocity.magnitude * 3.6f:F1} km/h");
        GUILayout.Label($"Desde el último contacto ({lastAction}):\n  deslizó {slideDist:F1} m · rodó {rollDist:F1} m · aire {airDist:F1} m");

        if (dribble != null)
        {
            GUILayout.Space(6);
            dribble.controlEnabled = GUILayout.Toggle(dribble.controlEnabled, " Control con intención (IK) [I]");
            dribble.mode = (DribbleController.ContactMode)GUILayout.Toolbar((int)dribble.mode, ModeNames);
            dribble.preferredFoot = (DribbleController.Foot)GUILayout.Toolbar((int)dribble.preferredFoot, PreferredFootNames);
            if (dribble.mode == DribbleController.ContactMode.Planificado)
                dribble.avoidAccidentalContacts = GUILayout.Toggle(dribble.avoidAccidentalContacts, " Evitar choques accidentales al conducir");
            GUILayout.Label(dribble.InPossession ? "Balón en posesión" : "Balón suelto");
            GUILayout.Label($"Fuerza de conducción: {dribble.touchFactor:F2} × velocidad del jugador");
            dribble.touchFactor = GUILayout.HorizontalSlider(dribble.touchFactor, 1.05f, 2f);

            DribbleController.TouchReport rep = dribble.LastReport;
            if (rep.valid)
            {
                string result = !rep.finished ? "en curso…"
                              : !rep.contacted ? "el pie no llegó a tocar el balón"
                              : $"real {rep.actual.magnitude:F1} m/s, desvío {Vector3.Angle(rep.planned, rep.actual):F0}°";
                GUILayout.Label($"Último toque: {rep.description}\nplan {rep.planned.magnitude:F1} m/s → {result}");
            }
        }

        if (HasCharacter)
        {
            GUILayout.Space(6);
            GUILayout.Label("Contactos del cuerpo (más reciente arriba)");
            if (contacts.Count == 0) GUILayout.Label("  Corre hacia el balón para verlos.");
            for (int i = contacts.Count - 1; i >= Mathf.Max(0, contacts.Count - 6); i--)
            {
                Contact k = contacts[i];
                GUILayout.BeginHorizontal();
                Swatch(k.color);
                GUILayout.Label($"{k.part}: segmento a {k.segmentSpeed:F1} m/s, {k.angle:F0}° ({AngleText(k.angle)})\n" +
                                $"impulso {k.impulse.magnitude:F2} N·s → balón {k.ballSpeed * 3.6f:F0} km/h, {k.ballSpin:F1} rev/s");
                GUILayout.EndHorizontal();
            }

            GUILayout.Space(4);
            GUILayout.Label($"Velocidad de trote: {jogSpeed:F1} m/s");
            jogSpeed = GUILayout.HorizontalSlider(jogSpeed, 1.5f, 7f);
            GUILayout.Label($"Velocidad de carrera: {sprintSpeed:F1} m/s");
            sprintSpeed = GUILayout.HorizontalSlider(sprintSpeed, Mathf.Max(jogSpeed + 0.5f, 3f), 10f);
            GUILayout.Label("Ajústalas hasta que los pies no patinen sobre el césped.");
        }

        GUILayout.Space(6);
        GUILayout.Label("Condición de la cancha");
        int ci = GUILayout.SelectionGrid(conditionIndex, conditionNames, 2);
        if (ci != conditionIndex) ApplyCondition(ci);
        PitchCondition c = conditions[conditionIndex];
        GUILayout.Label($"μ = {c.friction:F2}   μr = {c.rollingResistance:F2}   e = {c.restitution:F2}");

        GUILayout.Space(6);
        autoDribble = GUILayout.Toggle(autoDribble, " Toques asistidos con pie virtual [T]");
        if (autoDribble)
        {
            GUILayout.Label($"Fuerza del toque: {touchFactor:F2} × velocidad del jugador");
            touchFactor = GUILayout.HorizontalSlider(touchFactor, 1.1f, 2.5f);
        }

        GUILayout.Space(6);
        GUILayout.Label("Traza del balón:");
        LegendRow(SlideColor, "deslizando");
        LegendRow(RollColor, "rodando");
        LegendRow(AirColor, "en el aire");
        GUILayout.Label("WASD mover · Shift sprint · M cámara lenta · I control\nEspacio (mantener) tirar · 1–5 tipo de golpe\nJ toque largo · K pase raso · L parar (pie virtual)");

        GUILayout.EndScrollView();
        GUILayout.EndArea();
    }

    static void LegendRow(Color c, string text)
    {
        GUILayout.BeginHorizontal();
        Swatch(c);
        GUILayout.Label(text);
        GUILayout.EndHorizontal();
    }

    static void Swatch(Color c)
    {
        Rect r = GUILayoutUtility.GetRect(14f, 14f, GUILayout.Width(14f), GUILayout.Height(14f));
        r.y += 3f;
        Color prev = GUI.color;
        GUI.color = c;
        GUI.DrawTexture(r, Texture2D.whiteTexture);
        GUI.color = prev;
    }
}
