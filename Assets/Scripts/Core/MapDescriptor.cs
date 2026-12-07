using UnityEngine;

/// <summary>
/// Identité de la carte (bâtiment) chargée dans la scène. Posé sur la racine du prefab de carte par l'outil
/// « Outils BIM VR › Carte : importer un FBX Revit » ; son identifiant est écrit dans le manifeste de session
/// (<see cref="SessionManifest"/>, champ <c>map</c>) pour que le pipeline d'analyse TRACE sache sur quel
/// bâtiment l'activité a eu lieu, donc quelle solution de référence appliquer au score de performance.
/// Les scènes d'origine (XP1, XP2, XP3) n'en ont pas : leur manifeste porte une carte vide.
/// </summary>
[DisallowMultipleComponent]
public class MapDescriptor : MonoBehaviour
{
    [Tooltip("Identifiant de la carte, sans espace (ex. batiment_b_niveau2). Repris dans le manifeste de session.")]
    public string mapId = "";
    [Tooltip("Fichier FBX exporté de Revit dont la carte est issue.")]
    public string sourceFile = "";
    [Tooltip("Facteur d'échelle appliqué à la racine du modèle (1 = taille réelle, Unity convertit déjà les unités du FBX en mètres).")]
    public float scale = 1f;
    [Tooltip("Décalage (m) appliqué à la racine pour amener le sol de référence à y = 0 et centrer le bâtiment.")]
    public Vector3 offset = Vector3.zero;

    /// <summary>Identifiant de la carte active dans la scène, ou chaîne vide (carte d'origine de la scène).</summary>
    public static string ActiveId
    {
        get
        {
            foreach (var descriptor in FindObjectsOfType<MapDescriptor>())
                if (descriptor.isActiveAndEnabled && !string.IsNullOrEmpty(descriptor.mapId))
                    return descriptor.mapId;
            return "";
        }
    }
}
