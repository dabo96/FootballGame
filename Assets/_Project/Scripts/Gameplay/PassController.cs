using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Decide el pase: a quién y con cuánta fuerza. Lo ejecuta el DribbleController con el pie que toque.
///  - Pulsación corta: pase normal al compañero que esté hacia donde apuntas. Mantener: más fuerte.
///  - Se puede pulsar antes de recibir: el pase sale de primera.
/// La IA usa el mismo camino llamando a Pass.
/// </summary>
[RequireComponent(typeof(DribbleController), typeof(PlayerMotor))]
public class PassController : MonoBehaviour
{
    static readonly List<PassController> players = new List<PassController>();

    public PlayerMotor motor;
    public DribbleController dribble;
    /// <summary>Entrada humana. Sin ella solo pasa si se lo pide la IA.</summary>
    [System.NonSerialized] public MatchInput controls;

    bool charging, holding;
    float pressedAt, power;

    void Awake()
    {
        if (motor == null) motor = GetComponent<PlayerMotor>();
        if (dribble == null) dribble = GetComponent<DribbleController>();
    }

    void OnEnable() => players.Add(this);
    void OnDisable() { players.Remove(this); charging = false; Release(); }

    void FixedUpdate()
    {
        if (holding && !charging && !dribble.KickPending && !dribble.IsKicking) Release();
    }

    /// <summary>Desde que se pide el pase hasta que la pierna termina el golpe, la dirección solo apunta: el jugador sigue
    /// corriendo hacia donde iba, sin girarse a mirar.</summary>
    void Hold()
    {
        if (holding) return;
        if (dribble.Owns) { motor.HoldCourse(this, dribble.BallVelocity); dribble.closeControl = true; }
        else if (dribble.ExpectsBall) motor.HoldStill(this);
        else return;   // todavía no le llega: puede seguir moviéndose
        holding = true;
    }

    void Release()
    {
        if (holding && motor != null) motor.ReleaseCourse(this);
        if (holding && dribble != null) dribble.closeControl = false;
        holding = false;
    }

    void Update()
    {
        if (controls == null) return;
        PassConfig c = dribble.PassSettings;
        if (controls.PassPressed) { charging = true; pressedAt = Time.unscaledTime; Hold(); }
        if (!charging) return;
        power = Mathf.Clamp01((Time.unscaledTime - pressedAt - c.tapTime) / Mathf.Max(0.01f, c.chargeTime));
        if (!controls.PassReleased && power < 1f) return;
        charging = false;
        Vector3 direction = motor.AimDirection.sqrMagnitude > 0.01f ? motor.AimDirection : motor.Facing;
        Pass(direction, power, FindReceiver(direction));
    }

    /// <summary>Pide el pase. receiver null = al espacio.</summary>
    public void Pass(Vector3 direction, float strength, DribbleController receiver)
    {
        Hold();
        dribble.RequestKick(direction, receiver, strength, dribble.PassSettings.buffer);
    }

    /// <summary>El compañero mejor alineado con la dirección; a igual ángulo, el más cercano.</summary>
    public DribbleController FindReceiver(Vector3 direction)
    {
        PassConfig c = dribble.PassSettings;
        DribbleController best = null;
        float bestScore = float.MaxValue;
        foreach (PassController other in players)
        {
            if (other == this || !other.isActiveAndEnabled) continue;
            Vector3 to = DribbleController.Flat(other.transform.position - transform.position);
            float distance = to.magnitude, angle = Vector3.Angle(direction, to);
            if (distance < 1.5f || distance > c.maxDistance || angle > c.searchAngle) continue;
            float score = angle / c.searchAngle + 0.5f * distance / c.maxDistance;
            if (score < bestScore) { bestScore = score; best = other.dribble; }
        }
        return best;
    }

    void OnGUI()
    {
        if (controls == null) return;
        float w = Mathf.Min(420f, Screen.width * 0.5f), x = (Screen.width - w) * 0.5f, y = Screen.height - 66f;
        Color previous = GUI.color;
        if (charging)
        {
            GUI.color = new Color(0f, 0f, 0f, 0.6f);
            GUI.DrawTexture(new Rect(x, y, w, 18f), Texture2D.whiteTexture);
            GUI.color = Color.Lerp(new Color(0.3f, 0.7f, 1f), Color.white, power);
            GUI.DrawTexture(new Rect(x + 3f, y + 3f, (w - 6f) * power, 12f), Texture2D.whiteTexture);
            GUI.color = previous;
            GUI.Label(new Rect(x, y - 22f, w, 20f), "Pase");
            return;
        }
        GUI.color = previous;
        DribbleController.KickReport k = dribble.LastKick;
        if (dribble.KickPending) GUI.Label(new Rect(x, y, w, 20f), "Pase pedido: sale al primer toque…");
        else if (k.valid)
            GUI.Label(new Rect(x, y, w, 40f), $"Último pase{(k.firstTime ? " de primera" : "")} ({k.foot}): {(k.receiver != null ? "al compañero" : "al espacio")}, " +
                                              $"{k.distance:F0} m, salida {k.launchSpeed * 3.6f:F0} km/h, error {Mathf.Abs(k.error):F1}°");
    }
}
