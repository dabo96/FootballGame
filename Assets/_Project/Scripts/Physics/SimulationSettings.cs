using UnityEngine;

/// <summary>
/// Paso de simulación del juego. El balón, los colliders del cuerpo y la IK del tiro están calculados para 100 Hz:
/// con 0.02 s un botín a 27 m/s avanza 54 cm por paso. Se aplica siempre al dar Play, diga lo que diga
/// Project Settings > Time.
/// </summary>
public static class SimulationSettings
{
    public const float FixedStep = 0.01f;
    /// <summary>Tope por frame: tras un tirón, la simulación se ralentiza en lugar de encadenar decenas de pasos.</summary>
    public const float MaxFrameStep = 0.1f;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    public static void Apply()
    {
        Time.fixedDeltaTime = FixedStep;
        Time.maximumDeltaTime = MaxFrameStep;
    }
}
