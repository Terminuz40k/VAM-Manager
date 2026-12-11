// Stand-ins for the parts of VaM's API the plugin uses, with the same names and shapes, so the
// plugin sources compile outside VaM. Only signatures matter; nothing here runs. On a machine with
// VaM, tools/check-plugin.ps1 compiles against the real assemblies instead.
namespace UnityEngine.Events
{
    public delegate void UnityAction();

    public class UnityEvent
    {
        public void AddListener(UnityAction call) { }
    }
}

namespace UnityEngine
{
    public enum TextAnchor { UpperLeft, UpperCenter, UpperRight, MiddleLeft, MiddleCenter, MiddleRight, LowerLeft, LowerCenter, LowerRight }

    public class Object
    {
        public string name { get { return null; } }
    }

    public class Component : Object
    {
        public GameObject gameObject { get { return null; } }

        public T[] GetComponentsInChildren<T>(bool includeInactive) { return null; }
    }

    public class Behaviour : Component { }

    public class MonoBehaviour : Behaviour
    {
        public Coroutine StartCoroutine(System.Collections.IEnumerator routine) { return null; }

        public void StopCoroutine(Coroutine routine) { }
    }

    public class Coroutine { }

    public class Time
    {
        public static float time { get { return 0f; } }
    }

    public class GameObject : Object
    {
        public T AddComponent<T>() where T : Component { return null; }

        public void SetActive(bool value) { }
    }

    public struct Color
    {
        public static Color white { get { return new Color(); } }

        public static Color gray { get { return new Color(); } }
    }

    public struct Vector2
    {
        public float x;
        public float y;

        public Vector2(float x, float y) { this.x = x; this.y = y; }
    }

    public struct Vector3
    {
        public float x;
        public float y;
        public float z;
    }

    public struct Rect
    {
        public Rect(float x, float y, float width, float height) { }
    }

    public class Texture : Object
    {
        public int width { get { return 0; } }

        public int height { get { return 0; } }
    }

    public class Texture2D : Texture { }

    public class Sprite : Object
    {
        public static Sprite Create(Texture2D texture, Rect rect, Vector2 pivot) { return null; }
    }
}

namespace UnityEngine.UI
{
    public class Graphic : MonoBehaviour { }

    public class Text : Graphic
    {
        public TextAnchor alignment { get; set; }
    }

    public class Image : Graphic
    {
        public Sprite sprite { get; set; }

        public bool preserveAspect { get; set; }
    }

    public class Button : MonoBehaviour
    {
        public UnityEngine.Events.UnityEvent onClick = new UnityEngine.Events.UnityEvent();
    }

    public class InputField : MonoBehaviour
    {
        public Text textComponent { get; set; }
    }
}

namespace MVR.FileManagementSecure
{
    public class ShortCut
    {
        public string path;
        public string package;
    }

    public static class FileManagerSecure
    {
        public static System.Collections.Generic.List<ShortCut> GetShortCutsForDirectory(string dir, bool allowNavigationAboveRegularDirectories = false, bool useFullPaths = false, bool generateAllFlattenedShortcut = false, bool includeRegularDirsInFlattenedShortcut = false) { return null; }

        public static bool FileExists(string path, bool onlySystemFiles = false) { return false; }

        public static bool DirectoryExists(string path, bool onlySystemDirectories = false) { return false; }

        public static string[] GetFiles(string dir, string pattern = null) { return new string[0]; }

        public static string[] GetDirectories(string dir, string pattern = null) { return new string[0]; }

        public static string ReadAllText(string path) { return ""; }

        public static void WriteAllText(string path, string text) { }

        public static byte[] ReadAllBytes(string path) { return new byte[0]; }

        public static void WriteAllBytes(string path, byte[] bytes) { }

        public static void CreateDirectory(string path) { }

        public static void DeleteFile(string path) { }
    }
}

public class ImageLoaderThreaded : UnityEngine.MonoBehaviour
{
    public delegate void ImageLoaderCallback(QueuedImage qi);

    public static ImageLoaderThreaded singleton;

    public void QueueThumbnail(QueuedImage qi) { }

    public class QueuedImage
    {
        public string imgPath;
        public bool isThumbnail;
        public bool hadError;
        public UnityEngine.Texture2D tex;
        public ImageLoaderCallback callback;
    }
}

public class UIDynamic : UnityEngine.MonoBehaviour
{
    public float height { get; set; }
}

public class UIDynamicButton : UIDynamic
{
    public UnityEngine.UI.Button button = new UnityEngine.UI.Button();
    public UnityEngine.UI.Text buttonText;
    public UnityEngine.UI.Image buttonImage;

    public string label { get; set; }

    public UnityEngine.Color buttonColor { get; set; }

    public UnityEngine.Color textColor { get; set; }
}

public class UIDynamicTextField : UIDynamic
{
    public UnityEngine.UI.Text UItext;

    public UnityEngine.Color backgroundColor { get; set; }
}

public class UIDynamicToggle : UIDynamic { }

public class UIDynamicPopup : UIDynamic { }

public class JSONStorableBool
{
    public delegate void SetBoolCallback(bool val);

    public JSONStorableBool(string paramName, bool startingValue, SetBoolCallback callback) { val = startingValue; }

    public bool val { get; set; }

    public bool valNoCallback { get; set; }

    public bool defaultVal { get; set; }
}

public class JSONStorableStringChooser
{
    public delegate void SetStringCallback(string val);

    public JSONStorableStringChooser(string paramName, System.Collections.Generic.List<string> choicesList, string startingValue, string displayName) { val = startingValue; }

    public JSONStorableStringChooser(string paramName, System.Collections.Generic.List<string> choicesList, string startingValue, string displayName, SetStringCallback callback) { val = startingValue; }

    public System.Collections.Generic.List<string> choices { get; set; }

    public string val { get; set; }

    public string valNoCallback { get; set; }
}

public class JSONStorableString
{
    public delegate void SetStringCallback(string val);

    public JSONStorableString(string name, string startingValue) { val = startingValue; }

    public JSONStorableString(string name, string startingValue, SetStringCallback callback) { val = startingValue; }

    public string val { get; set; }

    public UnityEngine.UI.InputField inputField { get; set; }
}

public class JSONStorableUrl : JSONStorableString
{
    public JSONStorableUrl(string name, string startingValue) : base(name, startingValue) { }
}

public class JSONStorable : UnityEngine.MonoBehaviour
{
    public JSONStorableUrl GetUrlJSONParam(string name) { return null; }

    public void CallAction(string actionName) { }

    public bool IsPresetFilePathAction(string name) { return false; }

    public void CallPresetFileAction(string actionName, string path) { }

    public System.Collections.Generic.List<string> GetFloatParamNames() { return null; }

    public JSONStorableFloat GetFloatJSONParam(string name) { return null; }

    public System.Collections.Generic.List<string> GetBoolParamNames() { return null; }

    public JSONStorableBool GetBoolJSONParam(string name) { return null; }
}

public class JSONStorableFloat
{
    public float defaultVal { get; set; }
}

public class Atom : JSONStorable
{
    public string type;

    public string uid { get { return ""; } }

    public JSONStorable GetStorableByID(string storeid) { return null; }
}

public class DAZDynamicItem : JSONStorable
{
    public string uid { get { return ""; } }

    public bool active { get { return false; } }
}

public class DAZClothingItem : DAZDynamicItem { }

public class DAZHairGroup : DAZDynamicItem { }

public class DAZCharacter : UnityEngine.MonoBehaviour
{
    public bool isMale;

    public string displayName;

    public string UVname;

    public DAZSkinV2 skin { get { return null; } }
}

/// <summary>The character's skinned mesh; only its DAZMesh is used (T2-5 mesh dump).</summary>
public class DAZSkinV2 : UnityEngine.MonoBehaviour
{
    public DAZMesh dazMesh;
}

public class VertexMap
{
    public int fromvert;

    public int tovert;
}

public class DAZVertexMap : VertexMap { }

public class DAZMesh : UnityEngine.MonoBehaviour
{
    public int numBaseVertices { get { return 0; } }

    public UnityEngine.Vector3[] baseVertices { get { return null; } }

    public UnityEngine.Vector2[] UV { get { return null; } }

    public DAZVertexMap[] baseVerticesToUVVertices { get { return null; } }

    public System.Collections.Generic.Dictionary<int, int> uvVertToBaseVert { get { return null; } }

    public int numUVVertices { get { return 0; } }

    public string[] materialNames { get { return null; } }

    public MeshPoly[] UVPolyList { get { return null; } }

    public MeshPoly[] basePolyList { get { return null; } }

    public DAZMeshGraft meshGraft;

    public DAZMesh graftTo;
}

/// <summary>A mesh polygon: its corners (3 or 4) and material number (T11-8e graft dump).</summary>
public class MeshPoly
{
    public int materialNum;

    public int[] vertices;
}

/// <summary>How a graft mesh is welded to the mesh it is grafted to (T11-8e).</summary>
public class DAZMeshGraft
{
    public DAZMeshGraftVertexPair[] vertexPairs;

    public int[] hiddenPolys;
}

public class DAZMeshGraftVertexPair
{
    public int vertexNum;

    public int graftToVertexNum;
}

public class DAZMergedMesh : DAZMesh
{
    public DAZMesh targetMesh;

    public DAZMesh graftMesh;

    public DAZMesh graft2Mesh;
}

/// <summary>A Person's "geometry" storable: its character, hair and clothing (P7-3).</summary>
public class DAZCharacterSelector : JSONStorable
{
    public DAZCharacter selectedCharacter { get { return null; } }

    public DAZCharacter[] femaleCharacters { get { return null; } }

    public DAZCharacter[] maleCharacters { get { return null; } }

    public void SelectCharacterByName(string characterName, bool fromRestore = false) { }

    public DAZHairGroup GetHairItem(string itemId) { return null; }

    public DAZClothingItem GetClothingItem(string itemId) { return null; }

    public bool SetActiveHairItem(string itemId, bool active, bool fromRestore = false) { return false; }

    public bool SetActiveClothingItem(string itemId, bool active, bool fromRestore = false) { return false; }
}

public class SuperController : UnityEngine.MonoBehaviour
{
    public static SuperController singleton { get { return null; } }

    public static void LogError(string message) { }

    public static void LogMessage(string message) { }

    public Atom GetSelectedAtom() { return null; }

    public System.Collections.Generic.List<Atom> GetAtoms() { return null; }

    public Atom GetAtomByUid(string uid) { return null; }

    public System.Collections.IEnumerator AddAtomByType(string type, string useuid = null, bool userInvoked = false, bool forceSelect = false, bool forceFocus = false) { return null; }

    public string NormalizePath(string path) { return path; }

    public void Load(string saveName = "savefile") { }
}

public class MVRScript : JSONStorable
{
    public virtual void Init() { }

    public UIDynamicButton CreateButton(string label, bool rightSide = false) { return new UIDynamicButton(); }

    public UIDynamicTextField CreateTextField(JSONStorableString jss, bool rightSide = false) { return new UIDynamicTextField(); }

    public UIDynamicToggle CreateToggle(JSONStorableBool jsb, bool rightSide = false) { return new UIDynamicToggle(); }

    public UIDynamicPopup CreatePopup(JSONStorableStringChooser jsc, bool rightSide = false) { return new UIDynamicPopup(); }

    public UIDynamicPopup CreateScrollablePopup(JSONStorableStringChooser jsc, bool rightSide = false) { return new UIDynamicPopup(); }
}

namespace MVR.Hub
{
    public class HubDownloader : JSONStorable
    {
        public delegate void SuccessCallback();

        public delegate void ErrorCallback(string err);

        public static HubDownloader singleton;

        public bool HubDownloaderEnabled { get { return false; } }

        public bool DownloadPackages(SuccessCallback successCallback, ErrorCallback errorCallback, string[] packagesList) { return false; }
    }
}
