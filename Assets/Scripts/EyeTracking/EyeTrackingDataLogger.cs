using System.IO;
using UnityEngine;

public class EyeTrackingDataLogger : MonoBehaviour
{
    private string folderName = "Data";
    private string filePath;
    [SerializeField] private EyeTrackingRay eyeTrackingRay;
    private StreamWriter writer;
    public bool IsRecording => isRecording;
    public string FilePath => filePath;
    public int SampleCount { get; private set; }
    private bool isRecording = false; // Contrôle l'état de l'enregistrement

    void Start()
    {
        StartRecording();
    }
    
    public void StartRecording()
    {
        if (isRecording)
        {
            Debug.LogWarning("Recording is already in progress!");
            return;
        }

        // Combine correctement les chemins
        string folderPath = Path.Combine(Application.persistentDataPath, folderName);
        
        // Crée le dossier si nécessaire
        if (!Directory.Exists(folderPath))
        {
            Directory.CreateDirectory(folderPath);
        }

        // Crée le nom du fichier au format date_heure + type de tracker
        string timestamp = System.DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss");
        string fileName = $"{timestamp}_EyeTrackingData.csv";

        // Chemin complet du fichier
        filePath = Path.Combine(folderPath, fileName);
        
        // Initialise le StreamWriter
        writer = new StreamWriter(filePath, false) { AutoFlush = true }; // N2 : rien ne reste en memoire  // false écrase le fichier existant
        writer.WriteLine(SessionClock.HeaderColumns + ";RayOriginX;RayOriginY;RayOriginZ;HitPointX;HitPointY;HitPointZ;ObjectHit");

        isRecording = true;
        Debug.Log("Recording started: " + filePath);
    }

    private void Update()
    {
        if (isRecording && eyeTrackingRay != null && eyeTrackingRay.TryGetRayHit(out RaycastHit hit))
        {
            // Culture invariante (point décimal) et nom d'objet sans « ; » : un seul format pour les analyses (9 novembre 2026).
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            Vector3 o = eyeTrackingRay.transform.position;
            writer.WriteLine(string.Join(";", SessionClock.Stamp(),
                o.x.ToString("F4", inv), o.y.ToString("F4", inv), o.z.ToString("F4", inv),
                hit.point.x.ToString("F4", inv), hit.point.y.ToString("F4", inv), hit.point.z.ToString("F4", inv),
                SessionClock.CsvField(hit.transform.name)));
            SampleCount++;
        }
    }

    public void AddMarker()
    {
        writer.WriteLine($"{SessionClock.Stamp()};MARKER");
        Debug.Log($"Marker ajouté dans le fichier CSV : {filePath}");
    }

    public void StopRecording()
    {
        if (!isRecording)
        {
            Debug.LogWarning("No recording is in progress to stop.");
            return;
        }

        isRecording = false;
        if (writer != null)
        {
            writer.Write($"END");

            writer.Close();
            writer = null;
        }
        Debug.Log("Recording stopped.");
    }


    private void OnDestroy()
    {
        Debug.Log("Application quittée sur OnDestroy. Arrêt de l'enregistremen Eye.");
        StopRecording(); // Assure que l'enregistrement est arrêté proprement
    }

    private void OnApplicationQuit()
    {
        Debug.Log("Application quittée. Arrêt de l'enregistrement EyeTracker.");
        StopRecording();
    }
    
    // private void OnApplicationPause(bool isPaused)
    // {
    //     if (isPaused)
    //     {
    //         Debug.Log("Application quittée sur OnApplicationPause. Arrêt de l'enregistremen Eye.");
    //         StopRecording(); // Assure que l'enregistrement est arrêté proprement
    //     }
    // }

}
