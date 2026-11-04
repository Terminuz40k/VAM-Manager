// Stand-ins for the parts of VaM's API the plugin uses, with the same names and shapes, so the
// plugin sources compile outside VaM. Only signatures matter; nothing here runs.
namespace UnityEngine.Events
{
    public class UnityEvent
    {
        public void AddListener(System.Action call) { }
    }
}

namespace UnityEngine.UI
{
    public class Button
    {
        public UnityEngine.Events.UnityEvent onClick = new UnityEngine.Events.UnityEvent();
    }
}

namespace UnityEngine
{
    public class MonoBehaviour { }
}

namespace MVR.FileManagementSecure
{
    public static class FileManagerSecure
    {
        public static bool FileExists(string path, bool onlySystemFiles = false) { return false; }

        public static string ReadAllText(string path) { return ""; }
    }
}

public class UIDynamic : UnityEngine.MonoBehaviour
{
    public float height { get; set; }
}

public class UIDynamicButton : UIDynamic
{
    public UnityEngine.UI.Button button = new UnityEngine.UI.Button();
}

public class UIDynamicTextField : UIDynamic { }

public class UIDynamicToggle : UIDynamic { }

public class UIDynamicPopup : UIDynamic { }

public class JSONStorableBool
{
    public delegate void SetBoolCallback(bool val);

    public JSONStorableBool(string paramName, bool startingValue, SetBoolCallback callback) { val = startingValue; }

    public bool val { get; set; }
}

public class JSONStorableStringChooser
{
    public delegate void SetStringCallback(string val);

    public JSONStorableStringChooser(string paramName, System.Collections.Generic.List<string> choicesList, string startingValue, string displayName, SetStringCallback callback) { val = startingValue; }

    public string val { get; set; }
}

public class JSONStorableString
{
    public JSONStorableString(string name, string startingValue) { val = startingValue; }

    public string val { get; set; }
}

public class SuperController
{
    public static void LogError(string message) { }

    public static void LogMessage(string message) { }
}

public class MVRScript : UnityEngine.MonoBehaviour
{
    public virtual void Init() { }

    public UIDynamicButton CreateButton(string label, bool rightSide = false) { return new UIDynamicButton(); }

    public UIDynamicTextField CreateTextField(JSONStorableString jss, bool rightSide = false) { return new UIDynamicTextField(); }

    public UIDynamicToggle CreateToggle(JSONStorableBool jsb, bool rightSide = false) { return new UIDynamicToggle(); }

    public UIDynamicPopup CreatePopup(JSONStorableStringChooser jsc, bool rightSide = false) { return new UIDynamicPopup(); }
}
