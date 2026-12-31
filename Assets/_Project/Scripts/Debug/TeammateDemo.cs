using UnityEngine;

/// <summary>
/// Compañero de prueba: se coloca a distancia de pase, recibe, controla y la devuelve. Usa los mismos componentes que
/// el jugador humano; aquí solo está la decisión de qué hacer.
/// </summary>
[DefaultExecutionOrder(-60)]   // decide antes de que el motor se mueva
public class TeammateDemo : MonoBehaviour
{
    public DribbleController human;
    public PlayerMotor motor;
    public DribbleController dribble;
    public PassController pass;
    [Tooltip("Distancia (m) al jugador entre la que se mantiene")]
    public float minDistance = 7f, maxDistance = 15f;
    [Tooltip("Tiempo (s) que retiene el balón controlado antes de devolverlo")]
    public float holdTime = 0.6f;

    // Medio campo de juego, con un margen
    const float HalfWidth = 32f, HalfLength = 50f;
    float controlledSince = -1f;
    bool repositioning;

    void FixedUpdate()
    {
        if (human == null || motor == null || dribble == null || pass == null || dribble.ball == null) return;
        BallPhysics.State ball = dribble.ball.CurrentState;
        Vector3 toHuman = DribbleController.Flat(human.transform.position - transform.position);
        Vector3 toBall = DribbleController.Flat(ball.position - transform.position);

        if (dribble.Owns)
        {
            motor.SetInput(Vector3.zero, false);
            bool settled = motor.Velocity.magnitude < 0.3f && DribbleController.Flat(ball.velocity).magnitude < 1f;
            if (!settled) controlledSince = -1f;
            else if (controlledSince < 0f) controlledSince = Time.fixedTime;
            else
            {
                motor.LookAt(toHuman);
                if (Time.fixedTime - controlledSince > holdTime && !dribble.KickPending && toHuman.magnitude > 3f)
                    pass.Pass(toHuman, 0f, human);
            }
            return;
        }
        controlledSince = -1f;

        // Un pase para él: se coloca solo (recepción)
        if (dribble.ball.intendedReceiver == transform) { motor.SetInput(Vector3.zero, false); return; }

        // Balón suelto que le queda más cerca que al jugador
        bool loose = !human.Owns && dribble.ball.intendedReceiver == null && ball.position.y < 0.6f;
        float humanDistance = DribbleController.Flat(ball.position - human.transform.position).magnitude;
        if (loose && toBall.magnitude < 12f && toBall.magnitude < humanDistance * 0.7f)
        {
            motor.SetInput(toBall.normalized, false);
            return;
        }

        // Apoyo: ni encima ni lejos, dentro del campo y mirando al balón
        float distance = toHuman.magnitude;
        if (distance > maxDistance + 2f || distance < minDistance - 1.5f) repositioning = true;
        if (distance < maxDistance - 2f && distance > minDistance) repositioning = false;
        Vector3 move = Vector3.zero;
        if (repositioning && distance > 0.1f)
        {
            move = distance > minDistance ? toHuman / distance : -toHuman / distance;
            Vector3 next = transform.position + move * 2f;
            if (Mathf.Abs(next.x) > HalfWidth || Mathf.Abs(next.z) > HalfLength) move = distance > minDistance ? move : Vector3.Cross(Vector3.up, move);
        }
        motor.SetInput(move, distance > maxDistance + 6f);
        if (move == Vector3.zero) motor.LookAt(toBall);
    }
}
