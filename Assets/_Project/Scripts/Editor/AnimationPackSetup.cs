using System.IO;
using UnityEditor;
using UnityEngine;

/// <summary>
/// Fútbol > 6. Preparar pack de animaciones
/// Convierte a Humanoid los FBX de Animations que sigan en Generic, usando el esqueleto de Main_character, para que
/// el personaje pueda reproducirlos. No toca los que ya estén configurados.
/// </summary>
public static class AnimationPackSetup
{
    const string Folder = "Assets/_Project/Animations", CharacterPath = "Assets/_Project/Models/Main_character.fbx";

    [MenuItem("Fútbol/6. Preparar pack de animaciones", priority = 6)]
    static void Prepare()
    {
        if (EditorApplication.isPlayingOrWillChangePlaymode) { Debug.LogError("Fútbol: detén el juego antes de preparar las animaciones."); return; }
        Avatar avatar = CharacterAvatar();
        if (avatar == null) return;

        string[] files = Directory.GetFiles(Folder, "*.fbx");
        int done = 0;
        try
        {
            for (int i = 0; i < files.Length; i++)
            {
                string path = files[i].Replace('\\', '/'), name = Path.GetFileNameWithoutExtension(path);
                if (EditorUtility.DisplayCancelableProgressBar("Preparando animaciones", name, (float)i / files.Length)) break;
                if (!(AssetImporter.GetAtPath(path) is ModelImporter importer) || importer.animationType == ModelImporterAnimationType.Human) continue;
                Convert(importer, name, avatar);
                done++;
            }
        }
        finally { EditorUtility.ClearProgressBar(); }
        Debug.Log($"Fútbol: {done} animaciones convertidas a Humanoid ({files.Length} en la carpeta).");
    }

    /// <summary>Convierte un solo clip. False si no se encuentra el avatar del personaje.</summary>
    public static bool ConvertToHumanoid(ModelImporter importer, string path)
    {
        Avatar avatar = CharacterAvatar();
        if (avatar == null) return false;
        Convert(importer, Path.GetFileNameWithoutExtension(path), avatar);
        return true;
    }

    static Avatar CharacterAvatar()
    {
        Avatar avatar = null;
        foreach (Object o in AssetDatabase.LoadAllAssetsAtPath(CharacterPath)) if (o is Avatar a) avatar = a;
        if (avatar != null && avatar.isHuman) return avatar;
        Debug.LogError("Fútbol: no encontré el avatar Humanoid de " + CharacterPath);
        return null;
    }

    static void Convert(ModelImporter importer, string name, Avatar avatar)
    {
        importer.animationType = ModelImporterAnimationType.Human;
        importer.avatarSetup = ModelImporterAvatarSetup.CopyFromOther;
        importer.sourceAvatar = avatar;
        ModelImporterClipAnimation[] clips = importer.defaultClipAnimations;
        bool loop = name.Contains("idle") || name.StartsWith("jog") || name.Contains("sidestep");
        foreach (ModelImporterClipAnimation c in clips)
        {
            c.name = name;
            c.loopTime = c.loopPose = loop;
            c.lockRootRotation = c.lockRootHeightY = true;   // el giro y la altura quedan en la pose
            c.lockRootPositionXZ = false;                    // el avance lo pone el código
            c.keepOriginalOrientation = c.keepOriginalPositionY = c.keepOriginalPositionXZ = true;
        }
        importer.clipAnimations = clips;
        importer.SaveAndReimport();
    }
}
