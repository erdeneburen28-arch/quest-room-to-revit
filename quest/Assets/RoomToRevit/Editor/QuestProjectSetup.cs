// One-click setup and build for the Room to Revit Quest app.
//
// Menu: Room to Revit > Set Up Project      (settings + scene only)
//       Room to Revit > Set Up and Build APK (settings + scene + Builds/RoomToRevit.apk)
//
// Batch mode:
//   Unity.exe -batchmode -quit -projectPath <quest> -buildTarget Android
//             -executeMethod RoomToRevit.EditorTools.QuestProjectSetup.SetupAndBuildBatch
// (SetupBatch = settings + scene only, BuildBatch = APK only.)
using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Meta.XR.MRUtilityKit;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.SceneManagement;
using UnityEditor.XR.Management;
using UnityEditor.XR.Management.Metadata;
using UnityEditor.XR.OpenXR.Features;
using UnityEngine;
using UnityEngine.XR.Management;
using UnityEngine.XR.OpenXR;
using UnityEngine.XR.OpenXR.Features.Interactions;
using UnityEngine.XR.OpenXR.Features.MetaQuestSupport;

namespace RoomToRevit.EditorTools
{
    public static class QuestProjectSetup
    {
        public const string ScenePath = "Assets/RoomToRevit/RoomToRevit.unity";
        public const string ApkPath = "Builds/RoomToRevit.apk";
        private const string MetaFeatureSetId = "com.meta.openxr.featureset.metaxr";
        private const int FixRounds = 3;

        [MenuItem("Room to Revit/Set Up Project")]
        public static void SetupMenu() => Run(false);

        [MenuItem("Room to Revit/Set Up and Build APK")]
        public static void SetupAndBuildMenu() => Run(true);

        // Batch mode: use with -quit. Exit code 1 if anything fails.
        public static void SetupBatch() { if (!Run(false)) EditorApplication.Exit(1); }
        public static void SetupAndBuildBatch() { if (!Run(true)) EditorApplication.Exit(1); }
        public static void BuildBatch() { if (!BuildApk()) EditorApplication.Exit(1); }

        private static void Log(string msg) => Debug.Log("[RoomToRevit setup] " + msg);

        private static bool Run(bool build)
        {
            try
            {
                if (EditorUserBuildSettings.activeBuildTarget != BuildTarget.Android)
                    EditorUserBuildSettings.SwitchActiveBuildTarget(BuildTargetGroup.Android, BuildTarget.Android);
                ConfigurePlayer();
                ConfigureXR();
                for (int i = 0; i < FixRounds; i++)
                {
                    Log($"Meta Project Setup Tool: fix-all round {i + 1}");
                    RunMetaFixAll();
                    AssetDatabase.SaveAssets();
                }
                // Re-apply our choices in case a fix changed them, then make the scene.
                ConfigurePlayer();
                ConfigureXR();
                ConfigureProjectConfig();
                FixOpenXRValidation();
                BuildScene();
                AssetDatabase.SaveAssets();
                ReportXR();
                bool ok = !build || BuildApk();
                Log(ok ? "FINISHED OK" : "FINISHED WITH ERRORS");
                return ok;
            }
            catch (Exception e)
            {
                Debug.LogError("[RoomToRevit setup] " + e);
                return false;
            }
        }

        // Calls Meta's internal OVRProjectSetup.FixTasks(..., blocking: true) so it runs right now
        // instead of waiting for editor updates (which batch mode does not give us).
        private static void RunMetaFixAll()
        {
            var t = typeof(OVRProjectSetup);
            var m = t.GetMethod("FixTasks", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
            if (m == null) { Debug.LogWarning("[RoomToRevit setup] OVRProjectSetup.FixTasks not found"); return; }
            var ps = m.GetParameters();
            var args = new object[ps.Length];
            for (int i = 0; i < ps.Length; i++)
            {
                var p = ps[i];
                if (p.Name == "buildTargetGroup") args[i] = BuildTargetGroup.Android;
                else if (p.Name == "blocking") args[i] = true;
                else if (p.Name == "logMessages") args[i] = Enum.ToObject(p.ParameterType, 1); // Summary
                else args[i] = p.HasDefaultValue ? p.DefaultValue : null;
            }
            m.Invoke(null, args);
        }
        // ---------- Player settings ----------

        private static void ConfigurePlayer()
        {
            var android = NamedBuildTarget.Android;
            PlayerSettings.companyName = "RoomToRevit";
            PlayerSettings.productName = "Room to Revit";
            PlayerSettings.SetApplicationIdentifier(android, "com.roomtorevit.quest");
            PlayerSettings.bundleVersion = "0.1";
            PlayerSettings.SetScriptingBackend(android, ScriptingImplementation.IL2CPP);
            PlayerSettings.Android.targetArchitectures = AndroidArchitecture.ARM64;
            if ((int)PlayerSettings.Android.minSdkVersion < 32)
                PlayerSettings.Android.minSdkVersion = (AndroidSdkVersions)32;
            PlayerSettings.Android.forceInternetPermission = true;
            PlayerSettings.colorSpace = ColorSpace.Linear;
            PlayerSettings.SetUseDefaultGraphicsAPIs(BuildTarget.Android, false);
            PlayerSettings.SetGraphicsAPIs(BuildTarget.Android, new[] { UnityEngine.Rendering.GraphicsDeviceType.Vulkan });
            Log("Player settings: Android, ARM64, IL2CPP, min API 32, Internet required, Vulkan, linear colour.");
        }

        // ---------- XR (OpenXR + Meta) ----------

        private static void ConfigureXR()
        {
            var perTarget = GetOrCreateXRSettings();
            if (!perTarget.HasManagerSettingsForBuildTarget(BuildTargetGroup.Android))
                perTarget.CreateDefaultManagerSettingsForBuildTarget(BuildTargetGroup.Android);
            var general = perTarget.SettingsForBuildTarget(BuildTargetGroup.Android);
            general.InitManagerOnStart = true;
            if (!general.Manager.activeLoaders.Any(l => l is OpenXRLoader))
                XRPackageMetadataStore.AssignLoader(general.Manager, typeof(OpenXRLoader).FullName, BuildTargetGroup.Android);
            EditorUtility.SetDirty(general.Manager);
            EditorUtility.SetDirty(general);

            var featureSet = OpenXRFeatureSetManager.GetFeatureSetWithId(BuildTargetGroup.Android, MetaFeatureSetId);
            if (featureSet != null && !featureSet.isEnabled)
            {
                featureSet.isEnabled = true;
                OpenXRFeatureSetManager.SetFeaturesFromEnabledFeatureSets(BuildTargetGroup.Android);
            }

            var oxr = OpenXRSettings.GetSettingsForBuildTargetGroup(BuildTargetGroup.Android);
            if (oxr != null)
            {
                foreach (var f in oxr.GetFeatures())
                {
                    if (f is MetaQuestFeature || f is OculusTouchControllerProfile || f is Meta.XR.MetaXRFeature)
                    {
                        f.enabled = true;
                        EditorUtility.SetDirty(f);
                    }
                    // The app uses controllers only; this feature fails OpenXR validation without
                    // Unity's Hand Tracking Subsystem, so switch it off.
                    else if (f.GetType().Name == "MetaHandTrackingDataSourceFeature" && f.enabled)
                    {
                        f.enabled = false;
                        EditorUtility.SetDirty(f);
                    }
                }
                EditorUtility.SetDirty(oxr);
            }
            AssetDatabase.SaveAssets();
        }

        // Applies the automatic fixes from Unity's OpenXR Project Validation (the same as
        // clicking "Fix All" in Project Settings > XR Plug-in Management > Project Validation).
        private static void FixOpenXRValidation()
        {
            for (int round = 0; round < 3; round++)
            {
                var issues = new System.Collections.Generic.List<UnityEngine.XR.OpenXR.Features.OpenXRFeature.ValidationRule>();
                UnityEditor.XR.OpenXR.OpenXRProjectValidation.GetCurrentValidationIssues(issues, BuildTargetGroup.Android);
                if (issues.Count == 0) break;
                foreach (var issue in issues)
                {
                    Log((issue.error ? "OpenXR error: " : "OpenXR warning: ") + issue.message);
                    if (issue.fixIt != null && issue.fixItAutomatic)
                    {
                        try { issue.fixIt(); } catch (Exception e) { Debug.LogWarning("[RoomToRevit setup] fix failed: " + e.Message); }
                    }
                }
                AssetDatabase.SaveAssets();
            }
        }

        private static XRGeneralSettingsPerBuildTarget GetOrCreateXRSettings()
        {
            EditorBuildSettings.TryGetConfigObject(XRGeneralSettings.k_SettingsKey, out XRGeneralSettingsPerBuildTarget s);
            if (s != null) return s;
            if (!AssetDatabase.IsValidFolder("Assets/XR")) AssetDatabase.CreateFolder("Assets", "XR");
            s = ScriptableObject.CreateInstance<XRGeneralSettingsPerBuildTarget>();
            AssetDatabase.CreateAsset(s, "Assets/XR/XRGeneralSettingsPerBuildTarget.asset");
            AssetDatabase.SaveAssets();
            EditorBuildSettings.AddConfigObject(XRGeneralSettings.k_SettingsKey, s, true);
            return s;
        }

        private static void ReportXR()
        {
            var general = XRGeneralSettingsPerBuildTarget.XRGeneralSettingsForBuildTarget(BuildTargetGroup.Android);
            string loaders = general?.Manager == null ? "none" : string.Join(", ", general.Manager.activeLoaders.Select(l => l.GetType().Name));
            Log("Android XR loaders: " + loaders);
            var oxr = OpenXRSettings.GetSettingsForBuildTargetGroup(BuildTargetGroup.Android);
            if (oxr != null)
                Log("Enabled OpenXR features: " + string.Join(", ", oxr.GetFeatures().Where(f => f.enabled).Select(f => f.GetType().Name)));
        }

        // ---------- Meta project config (manifest) ----------

        private static void ConfigureProjectConfig()
        {
            var cfg = OVRProjectConfig.CachedProjectConfig;
            cfg.insightPassthroughSupport = OVRProjectConfig.FeatureSupport.Required;
            cfg.sceneSupport = OVRProjectConfig.FeatureSupport.Required;
            cfg.anchorSupport = OVRProjectConfig.AnchorSupport.Enabled;
            // Adds horizonos.permission.HEADSET_CAMERA to the Android manifest (needs passthrough support).
            cfg.isPassthroughCameraAccessEnabled = true;
            cfg.handTrackingSupport = OVRProjectConfig.HandTrackingSupport.ControllersAndHands; // bare hands can use the app too
            OVRProjectConfig.CommitProjectConfig(cfg);
            Log("Meta config: passthrough required, scene required (USE_SCENE permission), anchors enabled.");
        }

        // ---------- Scene ----------

        private static void BuildScene()
        {
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

            // Camera rig
            var rigPrefab = FindPrefab("OVRCameraRig", "com.meta.xr.sdk.core");
            var rig = (GameObject)PrefabUtility.InstantiatePrefab(rigPrefab, scene);
            rig.name = "OVRCameraRig";
            var mgr = rig.GetComponent<OVRManager>() ?? rig.AddComponent<OVRManager>();
            mgr.trackingOriginType = OVRManager.TrackingOrigin.FloorLevel;
            mgr.isInsightPassthroughEnabled = true;
            SetMember(mgr, "requestScenePermissionOnStartup", true);

            foreach (var cam in rig.GetComponentsInChildren<Camera>(true))
            {
                cam.clearFlags = CameraClearFlags.SolidColor;
                cam.backgroundColor = new Color(0f, 0f, 0f, 0f);
            }

            // In this SDK version the passthrough layer is always composited as an underlay.
            rig.AddComponent<OVRPassthroughLayer>();

            // MR Utility Kit
            var mrukPrefab = FindPrefab("MRUK", "com.meta.xr.mrutilitykit");
            var mrukGo = (GameObject)PrefabUtility.InstantiatePrefab(mrukPrefab, scene);
            var mruk = mrukGo.GetComponent<MRUK>();
            mruk.SceneSettings.DataSource = MRUK.SceneDataSource.Device;
            mruk.SceneSettings.LoadSceneOnStartup = true;
            EditorUtility.SetDirty(mruk);

            // Our sender + walk-around scanner (milestone 3)
            var sender = new GameObject("Room To Revit");
            sender.AddComponent<RoomToRevit.RoomScanSender>();
            sender.AddComponent<Meta.XR.EnvironmentRaycastManager>();
            var pca = sender.AddComponent<Meta.XR.PassthroughCameraAccess>();
            pca.CameraPosition = Meta.XR.PassthroughCameraAccess.CameraPositionType.Left;
            pca.RequestedResolution = new Vector2Int(1280, 960);
            sender.AddComponent<RoomToRevit.ScanCapture>();
            sender.AddComponent<RoomToRevit.LayerView>();
            sender.AddComponent<RoomToRevit.HudMenu>();
            // ScanCapture asks for the headset camera permission itself, so OVRManager must not
            // also ask at startup. (The manifest entry is set in ConfigureProjectConfig.)
            SetMember(mgr, "requestPassthroughCameraAccessPermissionOnStartup", false);

            EditorSceneManager.SaveScene(scene, ScenePath);
            EditorBuildSettings.scenes = new[] { new EditorBuildSettingsScene(ScenePath, true) };
            Log("Scene saved: " + ScenePath);
        }

        private static GameObject FindPrefab(string name, string package)
        {
            foreach (var guid in AssetDatabase.FindAssets($"{name} t:Prefab", new[] { "Packages/" + package }))
            {
                var path = AssetDatabase.GUIDToAssetPath(guid);
                if (Path.GetFileNameWithoutExtension(path) == name)
                    return AssetDatabase.LoadAssetAtPath<GameObject>(path);
            }
            throw new Exception($"Prefab {name} not found in {package}");
        }

        private static void SetMember(object target, string name, object value)
        {
            const BindingFlags f = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            var t = target.GetType();
            var field = t.GetField(name, f);
            if (field != null) { field.SetValue(target, value); return; }
            var prop = t.GetProperty(name, f);
            if (prop != null && prop.CanWrite) { prop.SetValue(target, value); return; }
            Debug.LogWarning($"[RoomToRevit setup] {t.Name}.{name} not found");
        }

        // ---------- Build ----------

        private static bool BuildApk()
        {
            Directory.CreateDirectory(Path.GetDirectoryName(ApkPath));
            EditorUserBuildSettings.buildAppBundle = false;
            var report = BuildPipeline.BuildPlayer(new BuildPlayerOptions
            {
                scenes = new[] { ScenePath },
                locationPathName = ApkPath,
                target = BuildTarget.Android,
                targetGroup = BuildTargetGroup.Android,
                options = BuildOptions.None,
            });
            var s = report.summary;
            Log($"Build result: {s.result}, errors: {s.totalErrors}, size: {s.totalSize / (1024 * 1024)} MB, output: {s.outputPath}");
            return s.result == UnityEditor.Build.Reporting.BuildResult.Succeeded;
        }
    }
}
