using UnityEditor;
using UnityEngine;

/// <summary>
/// Al cargar el proyecto crea los assets de ajustes que falten (nunca sobrescribe los existentes) y guarda el paso
/// de física correcto en Project Settings > Time.
/// </summary>
[InitializeOnLoad]
public static class TuningAssetSetup
{
    const string Root = "Assets/_Project/Resources";
    const string Folder = Root + "/" + TuningAsset.ResourcesFolder;

    static TuningAssetSetup() => EditorApplication.delayCall += OnLoad;

    static void OnLoad()
    {
        if (EditorApplication.isPlayingOrWillChangePlaymode) return;
        EnsureAssets();
        if (!Mathf.Approximately(Time.fixedDeltaTime, SimulationSettings.FixedStep))
        {
            FutbolProjectSetup.SaveTimeSettings();
            Debug.Log($"Fútbol: Fixed Timestep corregido y guardado ({SimulationSettings.FixedStep} s).");
        }
    }

    public static void EnsureAssets()
    {
        if (!AssetDatabase.IsValidFolder(Root)) AssetDatabase.CreateFolder("Assets/_Project", "Resources");
        if (!AssetDatabase.IsValidFolder(Folder)) AssetDatabase.CreateFolder(Root, TuningAsset.ResourcesFolder);
        Ensure<PlayerMovementConfig>(PlayerMovementConfig.AssetName);
        Ensure<DribbleConfig>(DribbleConfig.AssetName);
        Ensure<ShotConfig>(ShotConfig.AssetName);
        Ensure<PassConfig>(PassConfig.AssetName);
    }

    static void Ensure<T>(string name) where T : TuningAsset
    {
        string path = $"{Folder}/{name}.asset";
        if (System.IO.File.Exists(path)) return;   // existe aunque aún no se haya importado
        AssetDatabase.CreateAsset(ScriptableObject.CreateInstance<T>(), path);
        Debug.Log($"Fútbol: creado {path}");
    }
}
