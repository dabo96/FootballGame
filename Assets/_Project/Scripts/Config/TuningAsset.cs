using UnityEngine;

/// <summary>
/// Base de los ajustes de jugabilidad guardados como assets. Los componentes que se añaden al dar Play pierden
/// sus valores al detener el juego; un ScriptableObject los conserva.
/// </summary>
public abstract class TuningAsset : ScriptableObject
{
    public const string ResourcesFolder = "Ajustes";

    /// <summary>Carga el asset de Resources/Ajustes. Si no existe usa los valores por defecto y avisa.</summary>
    public static T Load<T>(string assetName) where T : TuningAsset
    {
        T asset = Resources.Load<T>(ResourcesFolder + "/" + assetName);
        if (asset != null) return asset;
        Debug.LogWarning($"Fútbol: falta Resources/{ResourcesFolder}/{assetName}. Se usan valores por defecto y los cambios " +
                         "no se guardarán. Ejecuta Fútbol > 1. Configurar proyecto.");
        return CreateInstance<T>();
    }

    /// <summary>Marca el asset como modificado cuando un valor se cambia por código (p. ej. los deslizadores de la demo).</summary>
    public void MarkDirty()
    {
#if UNITY_EDITOR
        if (UnityEditor.EditorUtility.IsPersistent(this)) UnityEditor.EditorUtility.SetDirty(this);
#endif
    }
}
