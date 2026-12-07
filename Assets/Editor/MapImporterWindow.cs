using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

/// <summary>
/// Nouvelle carte à partir d'un FBX exporté de Revit (menu « Outils BIM VR › Carte : importer un FBX Revit »).
///
/// Jusqu'ici chaque maquette était glissée à la main dans la scène, puis mise à l'échelle, étiquetée et munie de
/// colliders nœud par nœud. L'outil fait ce travail de façon reproductible :
///   1. copie le FBX dans <c>Assets/Maps/&lt;carte&gt;/</c>, où <see cref="MapModelPostprocessor"/> fixe les réglages
///      d'import (pas de caméra ni de lumière Revit, pas de collider d'import, unités du fichier) ;
///   2. classe les nœuds d'après la catégorie Revit en tête de leur nom (« Mur de base… », « Sol… », « Plafond… ») :
///      murs en couche et tag <c>Wall</c>, sols en couche et tag <c>Floor</c> avec zone de téléportation, plafonds avec
///      collider seul ; les noms Revit, qui portent l'identifiant d'élément entre crochets, ne sont pas modifiés
///      (ce sont eux qu'enregistre le suivi du regard) ;
///   3. applique l'échelle demandée, amène le sol de référence à y = 0 et centre le bâtiment ;
///   4. enregistre le prefab de carte avec son <see cref="MapDescriptor"/>, et écrit à côté <c>map.json</c>
///      (identifiant, échelle, décalage, emprise) et <c>nodes.csv</c> (nom ; catégorie ; identifiant Revit) pour le
///      pipeline d'analyse TRACE ;
///   5. sur demande, place la carte sous l'objet <c>Environment</c> de la scène ouverte.
/// </summary>
public class MapImporterWindow : EditorWindow
{
    public const string MapsRoot = "Assets/Maps";

    private string fbxPath = "";
    private string mapId = "";
    private float scale = 1f;
    private bool floorToZero = true;
    private bool useManualFloorLevel;
    private float manualFloorLevel;
    private bool centerOnOrigin = true;
    private bool collidersOnOtherNodes;
    private bool teleportOnFloors = true;
    private bool deactivateExistingModels;
    private string wallPrefixes = "Mur;Basic Wall;Curtain Wall;Wall";
    private string floorPrefixes = "Sol;Dalle;Plancher;Floor";
    private string ceilingPrefixes = "Plafond;Ceiling";
    private string ignoredPrefixes = "Vue 3D;3D View;Camera;Sun";
    private Vector2 scroll;
    private string lastReport = "";

    [MenuItem("Outils BIM VR/Carte : importer un FBX Revit")]
    public static void Open()
    {
        var window = GetWindow<MapImporterWindow>("Carte Revit");
        window.minSize = new Vector2(460, 520);
    }

    private void OnGUI()
    {
        scroll = EditorGUILayout.BeginScrollView(scroll);
        EditorGUILayout.HelpBox(
            "Export Revit : vue 3D ne montrant que ce qui doit être visible en VR, Fichier › Exporter › FBX. " +
            "Unity convertit les unités du fichier en mètres : laisser l'échelle à 1 pour un bâtiment à taille réelle.",
            MessageType.Info);

        EditorGUILayout.LabelField("Source", EditorStyles.boldLabel);
        using (new EditorGUILayout.HorizontalScope())
        {
            fbxPath = EditorGUILayout.TextField("Fichier FBX", fbxPath);
            if (GUILayout.Button("…", GUILayout.Width(28)))
            {
                string picked = EditorUtility.OpenFilePanel("FBX exporté de Revit", "", "fbx");
                if (!string.IsNullOrEmpty(picked))
                {
                    fbxPath = picked;
                    if (string.IsNullOrEmpty(mapId)) mapId = MapImportCore.SanitizeId(Path.GetFileNameWithoutExtension(picked));
                }
            }
        }
        mapId = EditorGUILayout.TextField(new GUIContent("Identifiant de carte", "Sans espace ; repris dans le manifeste de session et par TRACE."), mapId);

        EditorGUILayout.Space();
        EditorGUILayout.LabelField("Échelle et position", EditorStyles.boldLabel);
        scale = EditorGUILayout.FloatField(new GUIContent("Échelle", "1 = taille réelle."), scale);
        floorToZero = EditorGUILayout.Toggle(new GUIContent("Sol de référence à y = 0", "Les scénarios posent les objets et les joueurs à y = 0."), floorToZero);
        using (new EditorGUI.DisabledScope(!floorToZero))
        {
            useManualFloorLevel = EditorGUILayout.Toggle(new GUIContent("Niveau choisi à la main", "Sinon : dessus du sol le plus bas."), useManualFloorLevel);
            using (new EditorGUI.DisabledScope(!useManualFloorLevel))
                manualFloorLevel = EditorGUILayout.FloatField(new GUIContent("Hauteur du sol (m)", "Dans le repère du modèle mis à l'échelle ; les niveaux détectés sont listés dans le compte rendu."), manualFloorLevel);
        }
        centerOnOrigin = EditorGUILayout.Toggle("Centrer en X et Z", centerOnOrigin);

        EditorGUILayout.Space();
        EditorGUILayout.LabelField("Classement des nœuds (début du nom, séparés par « ; »)", EditorStyles.boldLabel);
        wallPrefixes = EditorGUILayout.TextField("Murs", wallPrefixes);
        floorPrefixes = EditorGUILayout.TextField("Sols", floorPrefixes);
        ceilingPrefixes = EditorGUILayout.TextField("Plafonds", ceilingPrefixes);
        ignoredPrefixes = EditorGUILayout.TextField(new GUIContent("Ignorés", "Nœuds désactivés (vue 3D, caméra, soleil)."), ignoredPrefixes);
        collidersOnOtherNodes = EditorGUILayout.Toggle(new GUIContent("Collider sur les autres nœuds", "Le suivi du regard ne voit que les nœuds munis d'un collider."), collidersOnOtherNodes);
        teleportOnFloors = EditorGUILayout.Toggle("Téléportation sur les sols", teleportOnFloors);

        EditorGUILayout.Space();
        EditorGUILayout.LabelField("Scène ouverte", EditorStyles.boldLabel);
        deactivateExistingModels = EditorGUILayout.Toggle(new GUIContent("Désactiver les maquettes en place", "Désactive les autres maquettes FBX déjà sous « Environment »."), deactivateExistingModels);

        EditorGUILayout.Space();
        using (new EditorGUI.DisabledScope(string.IsNullOrEmpty(fbxPath) || string.IsNullOrEmpty(mapId)))
        {
            if (GUILayout.Button("Créer le prefab de carte", GUILayout.Height(28))) Run(false);
            if (GUILayout.Button("Créer le prefab et le placer dans la scène ouverte", GUILayout.Height(28))) Run(true);
        }
        if (!string.IsNullOrEmpty(lastReport))
            EditorGUILayout.HelpBox(lastReport, MessageType.None);
        EditorGUILayout.EndScrollView();
    }

    private void Run(bool placeInScene)
    {
        var options = new MapImportOptions
        {
            fbxPath = fbxPath,
            mapId = MapImportCore.SanitizeId(mapId),
            scale = scale,
            floorToZero = floorToZero,
            manualFloorLevel = useManualFloorLevel ? manualFloorLevel : (float?)null,
            centerOnOrigin = centerOnOrigin,
            collidersOnOtherNodes = collidersOnOtherNodes,
            teleportOnFloors = teleportOnFloors,
            wallPrefixes = MapImportCore.SplitPrefixes(wallPrefixes),
            floorPrefixes = MapImportCore.SplitPrefixes(floorPrefixes),
            ceilingPrefixes = MapImportCore.SplitPrefixes(ceilingPrefixes),
            ignoredPrefixes = MapImportCore.SplitPrefixes(ignoredPrefixes),
        };
        try
        {
            MapImportResult result = MapImportCore.CreateMapPrefab(options);
            lastReport = result.Report;
            if (placeInScene)
                lastReport += "\n" + MapImportCore.PlaceInOpenScene(result.prefabPath, deactivateExistingModels);
            Debug.Log("[MapImporter] " + lastReport);
        }
        catch (Exception e)
        {
            lastReport = "Échec : " + e.Message;
            Debug.LogError("[MapImporter] " + e);
        }
    }
}

public enum MapNodeCategory { Other, Wall, Floor, Ceiling, Ignored }

public class MapImportOptions
{
    public string fbxPath;
    public string mapId;
    public float scale = 1f;
    public bool floorToZero = true;
    public float? manualFloorLevel;
    public bool centerOnOrigin = true;
    public bool collidersOnOtherNodes;
    public bool teleportOnFloors = true;
    public string[] wallPrefixes = { "Mur", "Basic Wall", "Curtain Wall", "Wall" };
    public string[] floorPrefixes = { "Sol", "Dalle", "Plancher", "Floor" };
    public string[] ceilingPrefixes = { "Plafond", "Ceiling" };
    public string[] ignoredPrefixes = { "Vue 3D", "3D View", "Camera", "Sun" };
}

public class MapImportResult
{
    public string prefabPath;
    public string descriptorPath;
    public string nodesPath;
    public int walls, floors, ceilings, others, ignored, colliders;
    public List<float> floorLevels = new List<float>();
    public List<string> warnings = new List<string>();

    public string Report
    {
        get
        {
            var sb = new StringBuilder();
            sb.Append($"Carte créée : {prefabPath}\n{walls} mur(s), {floors} sol(s), {ceilings} plafond(s), {others} autre(s) nœud(s), {ignored} ignoré(s), {colliders} collider(s).");
            if (floorLevels.Count > 0)
                sb.Append("\nNiveaux de sol détectés (m) : " + string.Join(" ; ", floorLevels.Select(v => v.ToString("F2", CultureInfo.InvariantCulture))));
            foreach (var w in warnings) sb.Append("\nAttention : " + w);
            sb.Append("\nÀ faire ensuite : voir « Nouvelle carte à partir d'un FBX Revit » dans le README (repères du scénario, NavMesh, solution de référence TRACE).");
            return sb.ToString();
        }
    }
}

/// <summary>Descripteur écrit dans <c>Assets/Maps/&lt;carte&gt;/map.json</c>, lu par l'équipe d'analyse (TRACE).</summary>
[Serializable]
public class MapDescriptorFile
{
    public string mapId;
    public string sourceFile;
    public string createdUtc;
    public string unityVersion;
    public float scale;
    public Vector3 offset;
    public Vector3 boundsMin;
    public Vector3 boundsMax;
    public float[] floorLevels;
    public int walls, floors, ceilings, others, ignored;
    public string note = "Coordonnées Unity (m) = position du nœud dans le FBX importé x scale + offset. Le sol de référence est à y = 0.";
}

public static class MapImportCore
{
    private const string WallName = "Wall";
    private const string FloorName = "Floor";
    private static readonly Regex ElementId = new Regex(@"\[(\d+)\]\s*$");

    public static string SanitizeId(string raw)
    {
        string id = Regex.Replace((raw ?? "").Trim(), @"[^A-Za-z0-9_-]+", "_").Trim('_');
        return id.Length == 0 ? "carte" : id;
    }

    public static string[] SplitPrefixes(string text)
    {
        return (text ?? "").Split(';').Select(p => p.Trim()).Where(p => p.Length > 0).ToArray();
    }

    /// <summary>Catégorie d'un nœud d'après le début de son nom (catégorie Revit), mot entier, sans tenir compte de la casse.</summary>
    public static MapNodeCategory Classify(string nodeName, MapImportOptions options)
    {
        if (StartsWithAny(nodeName, options.ignoredPrefixes)) return MapNodeCategory.Ignored;
        if (StartsWithAny(nodeName, options.wallPrefixes)) return MapNodeCategory.Wall;
        if (StartsWithAny(nodeName, options.floorPrefixes)) return MapNodeCategory.Floor;
        if (StartsWithAny(nodeName, options.ceilingPrefixes)) return MapNodeCategory.Ceiling;
        return MapNodeCategory.Other;
    }

    private static bool StartsWithAny(string nodeName, string[] prefixes)
    {
        if (string.IsNullOrEmpty(nodeName) || prefixes == null) return false;
        foreach (var prefix in prefixes)
        {
            if (!nodeName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
            // « Sol » ne doit pas reconnaître « Solid… » : le préfixe doit s'arrêter sur une fin de mot.
            if (nodeName.Length == prefix.Length || !char.IsLetterOrDigit(nodeName[prefix.Length])) return true;
        }
        return false;
    }

    /// <summary>Identifiant d'élément Revit porté par le nom du nœud (« … [1095042] »), ou chaîne vide.</summary>
    public static string RevitElementId(string nodeName)
    {
        Match m = ElementId.Match(nodeName ?? "");
        return m.Success ? m.Groups[1].Value : "";
    }

    /// <summary>Regroupe des hauteurs proches (tolérance en m) et renvoie les niveaux, du plus bas au plus haut.</summary>
    public static List<float> ClusterLevels(IEnumerable<float> heights, float tolerance = 0.15f)
    {
        var levels = new List<float>();
        foreach (float h in heights.OrderBy(v => v))
            if (levels.Count == 0 || h - levels[levels.Count - 1] > tolerance) levels.Add(h);
        return levels;
    }

    public static MapImportResult CreateMapPrefab(MapImportOptions options)
    {
        if (options.scale <= 0f) throw new ArgumentException("L'échelle doit être strictement positive.");
        string mapFolder = MapImporterWindow.MapsRoot + "/" + options.mapId;
        string modelAssetPath = CopyModelIntoProject(options.fbxPath, mapFolder);

        var model = AssetDatabase.LoadAssetAtPath<GameObject>(modelAssetPath);
        if (model == null) throw new InvalidOperationException("Unity n'a pas pu importer " + modelAssetPath);

        int wallLayer = LayerMask.NameToLayer(WallName), floorLayer = LayerMask.NameToLayer(FloorName);
        var result = new MapImportResult();
        if (wallLayer < 0 || floorLayer < 0) result.warnings.Add("couches « Wall » ou « Floor » absentes du projet : couches non affectées.");
        bool hasWallTag = TagExists(WallName), hasFloorTag = TagExists(FloorName);
        if (!hasWallTag || !hasFloorTag) result.warnings.Add("tags « Wall » ou « Floor » absents du projet : tags non affectés.");
        Type teleportType = options.teleportOnFloors ? FindType("TeleportationArea") : null;
        if (options.teleportOnFloors && teleportType == null) result.warnings.Add("composant TeleportationArea introuvable (XR Interaction Toolkit) : pas de téléportation sur les sols.");

        var instance = (GameObject)PrefabUtility.InstantiatePrefab(model);
        try
        {
            instance.name = options.mapId;
            instance.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
            instance.transform.localScale = Vector3.one * options.scale;

            var nodes = new StringBuilder("Name;Category;RevitElementId;HasCollider\n");
            var floorTops = new List<float>();
            bool hasBounds = false;
            Bounds bounds = new Bounds();

            foreach (Transform node in instance.GetComponentsInChildren<Transform>(true))
            {
                if (node == instance.transform) continue;
                GameObject go = node.gameObject;
                MapNodeCategory category = Classify(go.name, options);
                if (category == MapNodeCategory.Ignored)
                {
                    go.SetActive(false);
                    result.ignored++;
                    nodes.Append(CsvLine(go.name, category, false));
                    continue;
                }
                foreach (var camera in go.GetComponents<Camera>()) camera.enabled = false; // caméra Revit importée malgré tout
                foreach (var light in go.GetComponents<Light>()) light.enabled = false;

                var filter = go.GetComponent<MeshFilter>();
                var renderer = go.GetComponent<Renderer>();
                bool hasMesh = filter != null && filter.sharedMesh != null;
                if (renderer != null)
                {
                    if (!hasBounds) { bounds = renderer.bounds; hasBounds = true; }
                    else bounds.Encapsulate(renderer.bounds);
                }

                bool wantsCollider = hasMesh && (category != MapNodeCategory.Other || options.collidersOnOtherNodes);
                if (wantsCollider && go.GetComponent<Collider>() == null)
                {
                    go.AddComponent<MeshCollider>().sharedMesh = filter.sharedMesh;
                    result.colliders++;
                }

                switch (category)
                {
                    case MapNodeCategory.Wall:
                        result.walls++;
                        if (wallLayer >= 0) go.layer = wallLayer;
                        if (hasWallTag) go.tag = WallName;
                        break;
                    case MapNodeCategory.Floor:
                        result.floors++;
                        if (floorLayer >= 0) go.layer = floorLayer;
                        if (hasFloorTag) go.tag = FloorName;
                        if (renderer != null) floorTops.Add(renderer.bounds.max.y);
                        if (teleportType != null && hasMesh && go.GetComponent(teleportType) == null) go.AddComponent(teleportType);
                        break;
                    case MapNodeCategory.Ceiling:
                        result.ceilings++;
                        break;
                    default:
                        result.others++;
                        break;
                }
                nodes.Append(CsvLine(go.name, category, go.GetComponent<Collider>() != null));
            }

            if (result.walls == 0) result.warnings.Add("aucun mur reconnu : vérifier les préfixes (les distances au mur et l'accrochage des réservations en dépendent).");
            if (result.floors == 0) result.warnings.Add("aucun sol reconnu : vérifier les préfixes (téléportation et pose des objets en dépendent).");

            // Position : sol de référence à y = 0, bâtiment centré.
            result.floorLevels = ClusterLevels(floorTops);
            Vector3 offset = Vector3.zero;
            if (options.floorToZero)
            {
                if (options.manualFloorLevel.HasValue) offset.y = -options.manualFloorLevel.Value;
                else if (result.floorLevels.Count > 0) offset.y = -result.floorLevels[0];
                else if (hasBounds) offset.y = -bounds.min.y;
                if (!options.manualFloorLevel.HasValue && result.floorLevels.Count > 1)
                    result.warnings.Add("plusieurs niveaux de sol : le plus bas est mis à y = 0 ; pour un autre étage, cocher « Niveau choisi à la main ».");
            }
            if (options.centerOnOrigin && hasBounds)
            {
                offset.x = -bounds.center.x;
                offset.z = -bounds.center.z;
            }
            instance.transform.position = offset;
            if (hasBounds) bounds.center += offset;

            var descriptor = instance.GetComponent<MapDescriptor>();
            if (descriptor == null) descriptor = instance.AddComponent<MapDescriptor>();
            descriptor.mapId = options.mapId;
            descriptor.sourceFile = Path.GetFileName(modelAssetPath);
            descriptor.scale = options.scale;
            descriptor.offset = offset;

            result.prefabPath = mapFolder + "/" + options.mapId + ".prefab";
            PrefabUtility.SaveAsPrefabAsset(instance, result.prefabPath);

            var file = new MapDescriptorFile
            {
                mapId = options.mapId,
                sourceFile = descriptor.sourceFile,
                createdUtc = DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture),
                unityVersion = Application.unityVersion,
                scale = options.scale,
                offset = offset,
                boundsMin = hasBounds ? bounds.min : Vector3.zero,
                boundsMax = hasBounds ? bounds.max : Vector3.zero,
                floorLevels = result.floorLevels.Select(v => v + offset.y).ToArray(),
                walls = result.walls, floors = result.floors, ceilings = result.ceilings, others = result.others, ignored = result.ignored,
            };
            result.descriptorPath = mapFolder + "/map.json";
            result.nodesPath = mapFolder + "/nodes.csv";
            File.WriteAllText(result.descriptorPath, JsonUtility.ToJson(file, true), new UTF8Encoding(false));
            File.WriteAllText(result.nodesPath, nodes.ToString(), new UTF8Encoding(false));
        }
        finally
        {
            UnityEngine.Object.DestroyImmediate(instance);
        }
        AssetDatabase.Refresh();
        return result;
    }

    /// <summary>Place le prefab de carte sous « Environment » dans la scène ouverte. Renvoie un compte rendu.</summary>
    public static string PlaceInOpenScene(string prefabPath, bool deactivateExistingModels)
    {
        var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(prefabPath);
        if (prefab == null) return "Prefab introuvable : " + prefabPath;
        var scene = EditorSceneManager.GetActiveScene();
        GameObject environment = scene.GetRootGameObjects().FirstOrDefault(go => go.name == "Environment");
        if (environment == null)
        {
            environment = new GameObject("Environment");
            Undo.RegisterCreatedObjectUndo(environment, "Créer Environment");
        }

        int deactivated = 0;
        if (deactivateExistingModels)
        {
            foreach (Transform child in environment.transform)
            {
                if (!child.gameObject.activeSelf || !IsModelInstance(child.gameObject)) continue;
                Undo.RecordObject(child.gameObject, "Désactiver la maquette en place");
                child.gameObject.SetActive(false);
                deactivated++;
            }
        }

        var placed = (GameObject)PrefabUtility.InstantiatePrefab(prefab, environment.transform);
        Undo.RegisterCreatedObjectUndo(placed, "Placer la carte");
        EditorSceneManager.MarkSceneDirty(scene);
        Selection.activeGameObject = placed;
        return $"Carte placée sous « Environment » dans la scène {scene.name} ({deactivated} maquette(s) désactivée(s)). " +
               "Vérifier le panneau de choix du rôle, les repères du scénario et enregistrer la scène sous un nouveau nom.";
    }

    /// <summary>Instance d'un modèle FBX (directe ou par un prefab variant) : c'est une maquette de bâtiment.</summary>
    private static bool IsModelInstance(GameObject go)
    {
        if (go.GetComponent<MapDescriptor>() != null) return true;
        if (!PrefabUtility.IsPartOfPrefabInstance(go)) return false;
        foreach (var filter in go.GetComponentsInChildren<MeshFilter>(true))
        {
            if (filter.sharedMesh == null) continue;
            string source = AssetDatabase.GetAssetPath(filter.sharedMesh);
            return !string.IsNullOrEmpty(source) && source.EndsWith(".fbx", StringComparison.OrdinalIgnoreCase);
        }
        return false;
    }

    private static string CopyModelIntoProject(string fbxPath, string mapFolder)
    {
        if (string.IsNullOrEmpty(fbxPath) || !File.Exists(fbxPath)) throw new FileNotFoundException("FBX introuvable : " + fbxPath);
        if (!fbxPath.EndsWith(".fbx", StringComparison.OrdinalIgnoreCase)) throw new ArgumentException("Le fichier doit être un .fbx.");
        Directory.CreateDirectory(mapFolder);
        string target = mapFolder + "/" + Path.GetFileName(fbxPath);
        string full = Path.GetFullPath(fbxPath), fullTarget = Path.GetFullPath(target);
        if (!string.Equals(full, fullTarget, StringComparison.OrdinalIgnoreCase))
            File.Copy(full, fullTarget, true);
        AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);
        AssetDatabase.ImportAsset(target, ImportAssetOptions.ForceUpdate);
        return target;
    }

    private static string CsvLine(string nodeName, MapNodeCategory category, bool hasCollider)
    {
        string safe = (nodeName ?? "").Replace(';', ',').Replace('\r', ' ').Replace('\n', ' ');
        return safe + ";" + category + ";" + RevitElementId(nodeName) + ";" + (hasCollider ? "1" : "0") + "\n";
    }

    private static bool TagExists(string tag)
    {
        return UnityEditorInternal.InternalEditorUtility.tags.Contains(tag);
    }

    /// <summary>Type d'un composant de package cherché par son nom, pour ne pas lier cet outil au package.</summary>
    private static Type FindType(string simpleName)
    {
        foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
        {
            Type[] types;
            try { types = assembly.GetTypes(); }
            catch (System.Reflection.ReflectionTypeLoadException e) { types = e.Types; }
            foreach (var type in types)
                if (type != null && type.Name == simpleName && typeof(Component).IsAssignableFrom(type) && !type.IsAbstract)
                    return type;
        }
        return null;
    }
}

/// <summary>
/// Réglages d'import des maquettes rangées sous <c>Assets/Maps/</c> : les unités du fichier font foi (Revit exporte
/// en pieds, Unity convertit en mètres), ni caméra ni lumière Revit, pas de collider d'import (ils sont posés nœud
/// par nœud par <see cref="MapImportCore"/>), pas d'animation.
/// </summary>
public class MapModelPostprocessor : AssetPostprocessor
{
    private void OnPreprocessModel()
    {
        if (!assetPath.StartsWith(MapImporterWindow.MapsRoot + "/", StringComparison.OrdinalIgnoreCase)) return;
        var importer = (ModelImporter)assetImporter;
        importer.useFileScale = true;
        importer.globalScale = 1f;
        importer.importCameras = false;
        importer.importLights = false;
        importer.addCollider = false;
        importer.importAnimation = false;
        importer.importBlendShapes = false;
        importer.isReadable = false;
    }
}
