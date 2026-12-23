using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using VRC.SDK3.Avatars.Components;
using VRC.SDK3.Avatars.ScriptableObjects;
using Control = VRC.SDK3.Avatars.ScriptableObjects.VRCExpressionsMenu.Control;

public class QuickTogglesWindow : EditorWindow
{
  [Serializable]
  private class Entry
  {
    public string path = "";
    public GameObject target;
  }

  private const string Output = "Assets/Zayza/QuickToggles/Runtime/Toggles";
  private const string Backups = Output + "/Backups~";
  private const string Overflow = "More";
  private const int MaxControls = 8;

  private VRCAvatarDescriptor avatar;
  private AnimatorController fx;
  private VRCExpressionsMenu menu;
  private VRCExpressionParameters parameters;
  private readonly List<Entry> entries = new List<Entry> { new Entry() };
  private bool backup = true;
  private bool writeDefaults;
  private Vector2 scroll;

  [MenuItem("Tools/Zayza/Quick Toggles")]
  private static void Open() => GetWindow<QuickTogglesWindow>("Quick Toggles");

  private void OnGUI()
  {
    scroll = EditorGUILayout.BeginScrollView(scroll);

    EditorGUI.BeginChangeCheck();
    avatar = Field("Avatar", avatar, true);
    if (EditorGUI.EndChangeCheck()) ReadAvatar();

    using (new EditorGUILayout.HorizontalScope())
    {
      fx = Field("FX", fx, false);
      if (fx == null && GUILayout.Button("Create", GUILayout.Width(60))) Run(() => fx = CreateFx());
    }
    using (new EditorGUILayout.HorizontalScope())
    {
      menu = Field("Menu", menu, false);
      if (menu == null && GUILayout.Button("Create", GUILayout.Width(60))) Run(() => menu = CreateMenu("Menu"));
    }
    using (new EditorGUILayout.HorizontalScope())
    {
      parameters = Field("Parameters", parameters, false);
      if (parameters == null && GUILayout.Button("Create", GUILayout.Width(60))) Run(() => parameters = CreateParameters());
    }

    EditorGUILayout.Space();
    EditorGUILayout.LabelField("Toggles", EditorStyles.boldLabel);
    int remove = -1;
    for (int i = 0; i < entries.Count; i++)
    {
      using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
      {
        entries[i].path = EditorGUILayout.TextField("Menu Path", entries[i].path);
        using (new EditorGUILayout.HorizontalScope())
        {
          entries[i].target = Field("Object", entries[i].target, true);
          if (GUILayout.Button("X", GUILayout.Width(24))) remove = i;
        }
      }
    }
    if (remove >= 0) entries.RemoveAt(remove);
    if (GUILayout.Button("+ Add toggle")) entries.Add(new Entry());

    EditorGUILayout.Space();
    backup = EditorGUILayout.Toggle("Backup before generate", backup);
    writeDefaults = EditorGUILayout.Toggle("Write Defaults", writeDefaults);

    using (new EditorGUI.DisabledScope(avatar == null || entries.Count == 0))
      if (GUILayout.Button("Generate", GUILayout.Height(30))) Run(Generate);

    using (new EditorGUI.DisabledScope(!Directory.Exists(Backups)))
      if (GUILayout.Button("Restore last backup")) Run(Restore);

    EditorGUILayout.EndScrollView();
  }

  private static T Field<T>(string label, T value, bool sceneObjects) where T : UnityEngine.Object =>
      (T)EditorGUILayout.ObjectField(label, value, typeof(T), sceneObjects);

  private static void Run(Action action)
  {
    try { action(); }
    catch (Exception e)
    {
      Debug.LogException(e);
      EditorUtility.DisplayDialog("Quick Toggles", e.Message, "OK");
    }
  }

  private int FxIndex() =>
      Array.FindIndex(avatar.baseAnimationLayers, l => l.type == VRCAvatarDescriptor.AnimLayerType.FX);

  private void ReadAvatar()
  {
    fx = null;
    menu = null;
    parameters = null;
    if (avatar == null) return;
    int index = FxIndex();
    if (index >= 0 && !avatar.baseAnimationLayers[index].isDefault)
      fx = avatar.baseAnimationLayers[index].animatorController as AnimatorController;
    if (!avatar.customExpressions) return;
    menu = avatar.expressionsMenu;
    parameters = avatar.expressionParameters;
  }

  private void Generate()
  {
    int fxIndex = FxIndex();
    if (fxIndex < 0) throw new Exception("The avatar has no FX layer.");
    Validate();

    if (backup) Backup();

    if (fx == null) fx = CreateFx();
    if (menu == null) menu = CreateMenu("Menu");
    if (parameters == null) parameters = CreateParameters();

    foreach (var entry in entries) Build(entry);

    Undo.RecordObject(avatar, "Quick Toggles");
    avatar.customizeAnimationLayers = true;
    avatar.baseAnimationLayers[fxIndex].isDefault = false;
    avatar.baseAnimationLayers[fxIndex].animatorController = fx;
    avatar.customExpressions = true;
    avatar.expressionsMenu = menu;
    avatar.expressionParameters = parameters;
    EditorUtility.SetDirty(avatar);
    PrefabUtility.RecordPrefabInstancePropertyModifications(avatar);
    EditorUtility.SetDirty(fx);
    EditorUtility.SetDirty(parameters);
    AssetDatabase.SaveAssets();
    EditorUtility.DisplayDialog("Quick Toggles", $"{entries.Count} toggle(s) generated.", "OK");
  }

  private void Validate()
  {
    var used = new HashSet<string>();
    foreach (var entry in entries)
    {
      entry.path = string.Join("/", entry.path.Split('/').Select(s => s.Trim()).Where(s => s.Length > 0));
      if (entry.path.Length == 0) throw new Exception("Every toggle needs a menu path.");
      if (entry.path.Split('/').Contains(Overflow)) throw new Exception($"\"{Overflow}\" is a reserved name.");
      if (!used.Add(entry.path)) throw new Exception($"Duplicated menu path: {entry.path}");
      if (entry.target == null || entry.target == avatar.gameObject || !entry.target.transform.IsChildOf(avatar.transform))
        throw new Exception($"{entry.path}: the object must be a child of the avatar.");
      if (fx != null && fx.parameters.Any(p => p.name == "QT/" + entry.path && p.type != AnimatorControllerParameterType.Bool))
        throw new Exception($"{entry.path}: the FX parameter exists and is not a Bool.");
    }

    int cost = parameters != null ? parameters.CalcTotalCost() : 0;
    cost += entries.Count(e => parameters == null || parameters.FindParameter("QT/" + e.path) == null);
    if (cost > VRCExpressionParameters.MAX_PARAMETER_COST) throw new Exception("Not enough parameter memory.");

    foreach (var asset in ExistingAssets())
      if (!AssetDatabase.GetAssetPath(asset).StartsWith("Assets/"))
        throw new Exception($"{asset.name} is outside Assets. Copy it into Assets first.");
  }

  private List<UnityEngine.Object> ExistingAssets()
  {
    var assets = new List<UnityEngine.Object>();
    if (fx != null) assets.Add(fx);
    if (parameters != null) assets.Add(parameters);
    CollectMenus(menu, assets);
    return assets;
  }

  private static void CollectMenus(VRCExpressionsMenu current, List<UnityEngine.Object> assets)
  {
    if (current == null || assets.Contains(current)) return;
    assets.Add(current);
    foreach (var control in current.controls) CollectMenus(control.subMenu, assets);
  }

  private void Backup()
  {
    var paths = ExistingAssets().Select(AssetDatabase.GetAssetPath).Distinct().ToList();
    if (paths.Count == 0) return;
    AssetDatabase.SaveAssets();
    string folder = $"{Backups}/{DateTime.Now:yyyyMMdd_HHmmss_fff}";
    Directory.CreateDirectory(folder);
    for (int i = 0; i < paths.Count; i++) File.Copy(paths[i], $"{folder}/{i}.bak");
    File.WriteAllLines($"{folder}/manifest.txt", paths);
  }

  private void Restore()
  {
    string folder = Directory.GetDirectories(Backups).OrderBy(d => d).LastOrDefault();
    if (folder == null) throw new Exception("There are no backups.");
    if (!EditorUtility.DisplayDialog("Quick Toggles", $"Restore {Path.GetFileName(folder)}?", "Restore", "Cancel")) return;
    AssetDatabase.SaveAssets();
    var paths = File.ReadAllLines(Path.Combine(folder, "manifest.txt"));
    for (int i = 0; i < paths.Length; i++)
    {
      File.Copy(Path.Combine(folder, $"{i}.bak"), paths[i], true);
      AssetDatabase.ImportAsset(paths[i], ImportAssetOptions.ForceUpdate);
    }
    AssetDatabase.Refresh();
    ReadAvatar();
  }

  private void Build(Entry entry)
  {
    string parameter = "QT/" + entry.path;
    string objectPath = AnimationUtility.CalculateTransformPath(entry.target.transform, avatar.transform);
    bool startsOn = entry.target.activeSelf;
    string fileName = Sanitize($"{avatar.name}_{entry.path.Replace('/', '_')}");

    var off = SaveClip(objectPath, false, $"{Output}/{fileName}_Off.anim");
    var on = SaveClip(objectPath, true, $"{Output}/{fileName}_On.anim");
    BuildLayer(parameter, startsOn, off, on);
    SetParameter(parameter, startsOn);
    SetControl(entry.path.Split('/'), parameter);
  }

  private void BuildLayer(string parameter, bool startsOn, AnimationClip off, AnimationClip on)
  {
    var list = fx.parameters.ToList();
    var existing = list.FirstOrDefault(p => p.name == parameter);
    if (existing == null)
    {
      existing = new AnimatorControllerParameter { name = parameter, type = AnimatorControllerParameterType.Bool };
      list.Add(existing);
    }
    existing.defaultBool = startsOn;
    fx.parameters = list.ToArray();

    string layerName = parameter.Replace('/', '_').Replace('.', '_');
    int index = Array.FindIndex(fx.layers, l => l.name == layerName);
    if (index >= 0) fx.RemoveLayer(index);

    fx.AddLayer(layerName);
    var layers = fx.layers;
    layers[layers.Length - 1].defaultWeight = 1f;
    fx.layers = layers;

    var machine = layers[layers.Length - 1].stateMachine;
    var offState = AddState(machine, "Off", off);
    var onState = AddState(machine, "On", on);
    machine.defaultState = startsOn ? onState : offState;
    AddTransition(offState, onState, AnimatorConditionMode.If, parameter);
    AddTransition(onState, offState, AnimatorConditionMode.IfNot, parameter);
  }

  private AnimatorState AddState(AnimatorStateMachine machine, string stateName, AnimationClip clip)
  {
    var state = machine.AddState(stateName);
    state.motion = clip;
    state.writeDefaultValues = writeDefaults;
    return state;
  }

  private static void AddTransition(AnimatorState from, AnimatorState to, AnimatorConditionMode mode, string parameter)
  {
    var transition = from.AddTransition(to);
    transition.hasExitTime = false;
    transition.duration = 0f;
    transition.AddCondition(mode, 0f, parameter);
  }

  private static AnimationClip SaveClip(string objectPath, bool active, string assetPath)
  {
    EnsureFolder(Output);
    var clip = AssetDatabase.LoadAssetAtPath<AnimationClip>(assetPath);
    if (clip == null)
    {
      clip = new AnimationClip();
      AssetDatabase.CreateAsset(clip, assetPath);
    }
    clip.ClearCurves();
    var binding = EditorCurveBinding.FloatCurve(objectPath, typeof(GameObject), "m_IsActive");
    AnimationUtility.SetEditorCurve(clip, binding, AnimationCurve.Constant(0f, 1f / 60f, active ? 1f : 0f));
    EditorUtility.SetDirty(clip);
    return clip;
  }

  private void SetParameter(string parameter, bool startsOn)
  {
    var list = (parameters.parameters ?? new VRCExpressionParameters.Parameter[0]).ToList();
    var existing = list.FirstOrDefault(p => p.name == parameter);
    if (existing == null)
    {
      existing = new VRCExpressionParameters.Parameter { name = parameter, saved = true, networkSynced = true };
      list.Add(existing);
    }
    existing.valueType = VRCExpressionParameters.ValueType.Bool;
    existing.defaultValue = startsOn ? 1f : 0f;
    parameters.parameters = list.ToArray();
  }

  private void SetControl(string[] parts, string parameter)
  {
    var current = menu;
    for (int i = 0; i < parts.Length - 1; i++)
    {
      var found = Find(current, c => c.type == Control.ControlType.SubMenu && c.name == parts[i] && c.subMenu != null);
      if (found.control != null)
      {
        current = found.control.subMenu;
        continue;
      }
      var child = CreateMenu(parts[i]);
      AddControl(current, new Control { name = parts[i], type = Control.ControlType.SubMenu, subMenu = child });
      current = child;
    }

    string label = parts[parts.Length - 1];
    var toggle = Find(current, c => c.type == Control.ControlType.Toggle && c.parameter != null && c.parameter.name == parameter);
    if (toggle.control != null) return;
    AddControl(current, new Control
    {
      name = label,
      type = Control.ControlType.Toggle,
      parameter = new Control.Parameter { name = parameter },
      value = 1f
    });
  }

  private static (VRCExpressionsMenu owner, Control control) Find(VRCExpressionsMenu start, Func<Control, bool> match)
  {
    var visited = new HashSet<VRCExpressionsMenu>();
    var current = start;
    while (current != null && visited.Add(current))
    {
      var control = current.controls.FirstOrDefault(match);
      if (control != null) return (current, control);
      current = current.controls.FirstOrDefault(c => c.name == Overflow && c.subMenu != null)?.subMenu;
    }
    return (null, null);
  }

  private static void AddControl(VRCExpressionsMenu target, Control control)
  {
    while (target.controls.Count >= MaxControls)
    {
      var last = target.controls[target.controls.Count - 1];
      if (last.name != Overflow || last.subMenu == null)
      {
        var more = CreateMenu(Overflow);
        more.controls.Add(last);
        last = new Control { name = Overflow, type = Control.ControlType.SubMenu, subMenu = more };
        target.controls[target.controls.Count - 1] = last;
        EditorUtility.SetDirty(target);
        EditorUtility.SetDirty(more);
      }
      target = last.subMenu;
    }
    target.controls.Add(control);
    EditorUtility.SetDirty(target);
  }

  private static AnimatorController CreateFx() =>
      AnimatorController.CreateAnimatorControllerAtPath(NewPath("FX.controller"));

  private static VRCExpressionsMenu CreateMenu(string menuName)
  {
    var asset = CreateInstance<VRCExpressionsMenu>();
    AssetDatabase.CreateAsset(asset, NewPath(Sanitize(menuName) + ".asset"));
    return asset;
  }

  private static VRCExpressionParameters CreateParameters()
  {
    var asset = CreateInstance<VRCExpressionParameters>();
    asset.parameters = new VRCExpressionParameters.Parameter[0];
    AssetDatabase.CreateAsset(asset, NewPath("Parameters.asset"));
    return asset;
  }

  private static string NewPath(string fileName)
  {
    EnsureFolder(Output);
    return AssetDatabase.GenerateUniqueAssetPath($"{Output}/{fileName}");
  }

  private static void EnsureFolder(string folder)
  {
    if (AssetDatabase.IsValidFolder(folder)) return;
    string parent = Path.GetDirectoryName(folder).Replace('\\', '/');
    EnsureFolder(parent);
    AssetDatabase.CreateFolder(parent, Path.GetFileName(folder));
  }

  private static string Sanitize(string value) =>
      string.Concat(value.Split(Path.GetInvalidFileNameChars()));
}
