using System;
using System.Collections.Generic;
using System.IO;
using BepInEx;
using GorillaLocomotion;
using UnityEngine;
using UnityEngine.XR;
using Utilla;
using Utilla.Attributes;
using BepInEx.Configuration;
using System.Globalization;
using System.Net;
using System.Threading;
using System.Text.RegularExpressions;

namespace MyFirstMod
{
    [BepInPlugin("com.BirdTehBird.grabcube", "Grabbable Cube", "1.3.0")]
    [BepInDependency("org.legoandmars.gorillatag.utilla")]
    [ModdedGamemode]
    public class Plugin : BaseUnityPlugin
    {
        private bool inModdedRoom;
        private GameObject cube;
        private Rigidbody cubeBody;
        private Collider cubeCollider;

        // Grab state
        private Transform heldBy;
        private bool rightWasGripping, leftWasGripping;
        private Vector3 lastHandPos;
        private Vector3 handVelocity;

        private float grabDistance = 0.25f;
        private float throwPower = 1.2f;
        private bool hapticsOn = true;

        private GameObject mainPage, settingsPage;
        private Transform pageParent;
        private Texture2D gearTex;
        private TextMesh throwLabel, grabLabel, hapticLabel; // use TMPro.TextMeshPro if you switched

        // Cube look settings
        private float cubeSize = 0.15f;
        private int shapeIndex = 0; // 0 = cube, 1 = pyramid, 2 = orb
        private readonly string[] shapeNames = { "Cube", "Pyramid", "Orb" };
        private Dictionary<int, Mesh> shapeMeshes = new Dictionary<int, Mesh>();
        private TextMesh shapeLabel; // use TMPro.TextMeshPro here if you switched your labels to TMP
        private const float MinSize = 0.05f, MaxSize = 1f, SizeStep = 0.03f;
        private int textureIndex = -1;                 // -1 = default cyan
        private List<string> textureFiles = new List<string>();
        private Dictionary<string, Texture2D> textureCache = new Dictionary<string, Texture2D>();
        private string textureFolder;

        // Menu
        private const float TextScale = 0.004f;        // raise/lower if text is too big/small
        private GameObject menuRoot;
        private bool menuOpen;
        private bool yWasPressed;
        private float pressCooldown;
        private TextMesh sizeLabel, textureLabel;
        private class MenuButton { public GameObject go; public Renderer rend; public Action onPress; public Color baseColor; }
        private List<MenuButton> buttons = new List<MenuButton>();

        private static void MoveFolder(string oldPath, string newPath)
        {
            try
            {
                if (!Directory.Exists(oldPath)) return;

                if (!Directory.Exists(newPath))
                {
                    Directory.Move(oldPath, newPath);
                    return;
                }

                foreach (string f in Directory.GetFiles(oldPath))
                {
                    string dest = Path.Combine(newPath, Path.GetFileName(f));
                    if (!File.Exists(dest)) File.Move(f, dest);
                }
                Directory.Delete(oldPath, false); // only works if it's empty now
            }
            catch { /* not critical, the mod just uses the new folder */ }
        }


        private void Awake()
        {
            modFolder = Path.Combine(Paths.PluginPath, "Bird.pngs Shape Menu");
            Directory.CreateDirectory(modFolder);

            textureFolder = Path.Combine(modFolder, "CubeTextures");
            hoopFolder = Path.Combine(modFolder, "GorillaHoop");

            MoveFolder(Path.Combine(Paths.PluginPath, "CubeTextures"), textureFolder);
            MoveFolder(Path.Combine(Paths.PluginPath, "CubeHoop"), hoopFolder);

            // Delete copy of DLL sitting in plugins\
            try
            {
                string self = System.Reflection.Assembly.GetExecutingAssembly().Location;
                string selfDir = Path.GetFullPath(Path.GetDirectoryName(self)).TrimEnd('\\');
                string myDir = Path.GetFullPath(modFolder).TrimEnd('\\');

                if (string.Equals(selfDir, myDir, StringComparison.OrdinalIgnoreCase))
                {
                    string stray = Path.Combine(Paths.PluginPath, Path.GetFileName(self));
                    if (File.Exists(stray))
                    {
                        File.Delete(stray);
                        Logger.LogInfo("Grabbable Cube: removed duplicate DLL " + stray);
                    }
                }
            }

            catch (Exception e)
            {
                Logger.LogWarning("Grabbable Cube: couldn't remove duplicate DLL: " + e.Message);
            }

            Directory.CreateDirectory(textureFolder);
            Directory.CreateDirectory(hoopFolder);

            // Saved as BepInEx\config\GrabbableCube.cfg
            cfg = new ConfigFile(Path.Combine(Paths.ConfigPath, "com.BIRD.png.grabcube.cfg"), true);

            cfgSize = cfg.Bind("Cube", "Size", 0.15f, "Cube size in meters");
            cfgShape = cfg.Bind("Cube", "Shape", 0, "0 = Cube, 1 = Pyramid, 2 = Orb");
            cfgTexture = cfg.Bind("Cube", "Texture", "", "Picture file name from CubeTextures (empty = default)");
            cfgGravity = cfg.Bind("Cube", "Gravity", true, "Gravity on or off");
            cfgThrow = cfg.Bind("Settings", "ThrowPower", 1.2f, "Throw strength multiplier");
            cfgGrab = cfg.Bind("Settings", "GrabReach", 0.25f, "Grab reach in meters");
            cfgHaptics = cfg.Bind("Settings", "Haptics", true, "Controller vibration on menu presses");

            cubeSize = Mathf.Clamp(cfgSize.Value, MinSize, MaxSize);
            shapeIndex = Mathf.Clamp(cfgShape.Value, 0, shapeNames.Length - 1);
            currentTexture = cfgTexture.Value;
            gravityOn = cfgGravity.Value;
            throwPower = Mathf.Clamp(cfgThrow.Value, 0.5f, 3f);
            grabDistance = Mathf.Clamp(cfgGrab.Value, 0.1f, 0.8f);
            hapticsOn = cfgHaptics.Value;

            cfgHoop = cfg.Bind("Hoop", "Enabled", false, "Spawn the basketball hoop when you join a modded room");
            cfgHoopScale = cfg.Bind("Hoop", "Scale", 0.4f, "Hoop size multiplier (0.4 = backboard about 1.3 m wide)");
            cfgHoopUrl = cfg.Bind("Hoop", "DownloadUrl", "https://raw.githubusercontent.com/bird-the-bird/TheModWhereYouHaveACube/main/GorillaHoop/",
                                    "Folder URL that contains the six Hoop_* files");

            hoopOn = cfgHoop.Value;
            hoopScale = Mathf.Clamp(cfgHoopScale.Value, 0.1f, 2f);
            hoopUrl = cfgHoopUrl.Value;

            Logger.LogInfo("Grabbable Cube: plugin loaded, config = " + cfg.ConfigFilePath);
        }

        [ModdedGamemodeJoin]
        private void OnJoin(string gamemode)
        {
            Logger.LogInfo("Grabbable Cube: OnJoin fired, gamemode = " + gamemode);
            inModdedRoom = true;
            try
            {
                if (hoopOn) EnsureHoopFiles();
                SpawnCube();
                BuildMenu();
                Logger.LogInfo("Grabbable Cube: menu built, buttons = " + buttons.Count);
            }
            catch (Exception e)
            {
                Logger.LogError("Grabbable Cube: setup failed: " + e);
            }
        }

        [ModdedGamemodeLeave]
        private void OnLeave(string gamemode)
        {
            DestroyHoop();
            inModdedRoom = false;
            if (cube != null) Destroy(cube);
            if (menuRoot != null) Destroy(menuRoot);
            buttons.Clear();
            menuOpen = false;
            heldBy = null;
        }

        private const string HoopFolderApi =
    "https://api.github.com/repos/bird-the-bird/TheModWhereYouHaveACube/contents/GorillaHoop?ref=master";

        // Downloads every file in the GitHub folder into destFolder (skips files you already have)
        private static void DownloadGitHubFolder(string apiUrl, string destFolder)
        {
            ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072; // TLS 1.2
            Directory.CreateDirectory(destFolder);

            using (WebClient wc = new WebClient())
            {
                wc.Headers.Add("User-Agent", "GrabbableCubeMod"); // GitHub's API rejects requests without one

                string json = wc.DownloadString(apiUrl);

                foreach (Match m in Regex.Matches(json, "\"download_url\":\\s*\"([^\"]+)\""))
                {
                    string url = m.Groups[1].Value.Replace("\\/", "/");
                    string name = Path.GetFileName(Uri.UnescapeDataString(new Uri(url).AbsolutePath));
                    string dest = Path.Combine(destFolder, name);

                    if (File.Exists(dest)) continue;

                    string tmp = dest + ".tmp";
                    wc.DownloadFile(url, tmp);   // download to .tmp first so a half-finished file is never used
                    File.Move(tmp, dest);
                }
            }
        }

        private string modFolder;

        // ---------- CFG ----------

        private ConfigFile cfg;
        private ConfigEntry<float> cfgSize, cfgThrow, cfgGrab;
        private ConfigEntry<bool> cfgGravity, cfgHaptics;
        private ConfigEntry<int> cfgShape;
        private ConfigEntry<string> cfgTexture;
        private string currentTexture = ""; // file name of the chosen picture, "" = default

        // ---------- Materials ----------

        private Material MakeMaterial(Color color)
        {
            Shader shader = Shader.Find("GorillaTag/UberShader");
            if (shader == null) shader = Shader.Find("Universal Render Pipeline/Unlit");
            if (shader == null) shader = Shader.Find("Unlit/Color");
            Material m = new Material(shader);
            m.color = color;
            return m;
        }
        // Hoop
        private bool hoopOn;
        private GameObject hoop;
        private Renderer[] hoopRenderers;
        private Transform hoopHeldBy;
        private Vector3 hoopGrabOffset;
        private float hoopYawOffset;
        private bool hoopRightWas, hoopLeftWas;
        private float hoopScale = 0.4f;
        private string hoopFolder, hoopUrl, hoopError;
        private volatile int hoopState;   // 0 idle, 1 downloading, 2 ready, 3 failed
        private TextMesh hoopLabel;
        private ConfigEntry<bool> cfgHoop;
        private ConfigEntry<float> cfgHoopScale;
        private ConfigEntry<string> cfgHoopUrl;
        private static readonly string[] HoopFiles =
        {
    "Hoop_Back.obj", "Hoop_Back.png",
    "Hoop_Rim.obj",  "Hoop_Rim.png",
    "Hoop_Net.obj",  "Hoop_Net.png"
        };

        // ---------- Cube ----------

        private void SpawnCube()
        {
            if (cube != null) Destroy(cube);
            RefreshTextureList();

            cube = GameObject.CreatePrimitive(PrimitiveType.Cube);
            cube.GetComponent<Renderer>().material = MakeMaterial(Color.cyan);

            cubeCollider = cube.GetComponent<Collider>();
            cubeBody = cube.AddComponent<Rigidbody>();
            cubeBody.mass = 0.5f;
            cubeBody.collisionDetectionMode = CollisionDetectionMode.ContinuousDynamic;
            ApplyShape();
            ApplyGravity();

            Transform head = GTPlayer.Instance.headCollider.transform;
            cube.transform.position = head.position + head.forward * 0.6f;

            ApplyLook();
        }

        private void ApplyLook()
        {
            if (cube == null) return;

            cube.transform.localScale = Vector3.one * cubeSize;

            Renderer rend = cube.GetComponent<Renderer>();

            if (textureIndex < 0 || textureIndex >= textureFiles.Count)
            {
                rend.material = MakeMaterial(Color.cyan);
                return;
            }

            Texture2D tex = LoadTexture(textureFiles[textureIndex]);

            // Pick a shader that actually has a texture slot
            string[] candidates =
            {
    "Unlit/Texture",
    "Universal Render Pipeline/Unlit",
    "Standard",
    "Universal Render Pipeline/Lit",
    "GorillaTag/UberShader",
    "Sprites/Default"
            };

            Material m = null;
            foreach (string name in candidates)
            {
                Shader s = Shader.Find(name);
                if (s == null) continue;
                Material test = new Material(s);
                if (test.HasProperty("_MainTex") || test.HasProperty("_BaseMap"))
                {
                    m = test;
                    Logger.LogInfo("Grabbable Cube: texture shader = " + name);
                    break;
                }
                Destroy(test);
            }

            if (m == null)
            {
                Logger.LogError("Grabbable Cube: no texture-capable shader found");
                return;
            }

            m.color = Color.white;
            if (m.HasProperty("_MainTex")) m.SetTexture("_MainTex", tex);
            if (m.HasProperty("_BaseMap")) m.SetTexture("_BaseMap", tex);
            m.SetInt("_ZWrite", 1);
            m.SetInt("_Cull", 2);          // 2 = cull back faces
            m.renderQueue = 2000;          // opaque queue
            rend.material = m;
        }

        private Texture2D LoadTexture(string path)
        {
            Texture2D tex;
            if (textureCache.TryGetValue(path, out tex)) return tex;

            tex = new Texture2D(2, 2, TextureFormat.RGBA32, false);
            byte[] data = File.ReadAllBytes(path);

            var method = typeof(ImageConversion).GetMethod(
                "LoadImage", new System.Type[] { typeof(Texture2D), typeof(byte[]) });
            object ok = method.Invoke(null, new object[] { tex, data });

            Logger.LogInfo("Grabbable Cube: loaded " + Path.GetFileName(path) +
                           " ok=" + ok + " size=" + tex.width + "x" + tex.height);

            tex.wrapMode = TextureWrapMode.Clamp;
            textureCache[path] = tex;
            return tex;
        }

        private void RefreshTextureList()
        {
            textureFiles.Clear();
            textureFiles.AddRange(Directory.GetFiles(textureFolder, "*.png"));
            textureFiles.AddRange(Directory.GetFiles(textureFolder, "*.jpg"));
            textureFiles.AddRange(Directory.GetFiles(textureFolder, "*.jpeg"));

            textureIndex = textureFiles.FindIndex(f => Path.GetFileName(f) == currentTexture);
        }

        // ---------- Menu actions ----------

        private void ChangeSize(float amount)
        {
            cubeSize = Mathf.Clamp(cubeSize + amount, MinSize, MaxSize);
            ApplyLook();
            UpdateLabels();
        }
        private void ChangeShape(int direction)
        {
            shapeIndex = (shapeIndex + direction + shapeNames.Length) % shapeNames.Length;
            ApplyShape();
            UpdateLabels();
        }

        private void ApplyShape()
        {
            if (cube == null) return;

            cube.GetComponent<MeshFilter>().sharedMesh = GetShapeMesh(shapeIndex);

            // Swap the collider to match the shape
            DestroyImmediate(cube.GetComponent<Collider>());
            if (shapeIndex == 0)
            {
                cubeCollider = cube.AddComponent<BoxCollider>();
            }
            else if (shapeIndex == 1)
            {
                MeshCollider mc = cube.AddComponent<MeshCollider>();
                mc.sharedMesh = GetShapeMesh(1);
                mc.convex = true; // required for a moving Rigidbody
                cubeCollider = mc;
            }
            else
            {
                cubeCollider = cube.AddComponent<SphereCollider>();
            }

            // Keep trigger state correct if you change shape while holding it
            cubeCollider.isTrigger = heldBy != null;
        }

        private Mesh GetShapeMesh(int index)
        {
            Mesh m;
            if (shapeMeshes.TryGetValue(index, out m) && m != null) return m;

            if (index == 0) m = GetPrimitiveMesh(PrimitiveType.Cube);
            else if (index == 1) m = BuildPyramidMesh();
            else m = GetPrimitiveMesh(PrimitiveType.Sphere);

            shapeMeshes[index] = m;
            return m;
        }

        private Mesh GetPrimitiveMesh(PrimitiveType type)
        {
            GameObject tmp = GameObject.CreatePrimitive(type);
            Mesh m = tmp.GetComponent<MeshFilter>().sharedMesh;
            Destroy(tmp);
            return m;
        }

        private Mesh BuildPyramidMesh()
        {
            Vector3 a = new Vector3(-0.5f, -0.5f, -0.5f);
            Vector3 b = new Vector3(0.5f, -0.5f, -0.5f);
            Vector3 c = new Vector3(0.5f, -0.5f, 0.5f);
            Vector3 d = new Vector3(-0.5f, -0.5f, 0.5f);
            Vector3 t = new Vector3(0f, 0.5f, 0f);

            List<Vector3> verts = new List<Vector3>();
            List<Vector2> uvs = new List<Vector2>();
            List<int> tris = new List<int>();

            // Base (two triangles, facing down)
            AddTri(verts, uvs, tris, a, b, c, new Vector2(0, 0), new Vector2(1, 0), new Vector2(1, 1));
            AddTri(verts, uvs, tris, a, c, d, new Vector2(0, 0), new Vector2(1, 1), new Vector2(0, 1));

            // Four sides
            Vector2 u0 = new Vector2(0, 0), u1 = new Vector2(0.5f, 1), u2 = new Vector2(1, 0);
            AddSide(verts, uvs, tris, a, b, t);
            AddSide(verts, uvs, tris, b, c, t);
            AddSide(verts, uvs, tris, c, d, t);
            AddSide(verts, uvs, tris, d, a, t);

            Mesh mesh = new Mesh();
            mesh.name = "Pyramid";
            mesh.SetVertices(verts);
            mesh.SetUVs(0, uvs);
            mesh.SetTriangles(tris, 0);
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            return mesh;
        }
        private void AddSide(List<Vector3> verts, List<Vector2> uvs, List<int> tris,
                     Vector3 a, Vector3 b, Vector3 apex)
        {
            const int rows = 12; // more rows = smoother stretch

            for (int r = 0; r < rows; r++)
            {
                float v0 = (float)r / rows;
                float v1 = (float)(r + 1) / rows;

                Vector3 bl = Vector3.Lerp(a, apex, v0);
                Vector3 br = Vector3.Lerp(b, apex, v0);
                Vector3 tl = Vector3.Lerp(a, apex, v1);
                Vector3 tr = Vector3.Lerp(b, apex, v1);

                int i = verts.Count;
                verts.Add(bl); verts.Add(br); verts.Add(tl); verts.Add(tr);
                uvs.Add(new Vector2(0, v0)); uvs.Add(new Vector2(1, v0));
                uvs.Add(new Vector2(0, v1)); uvs.Add(new Vector2(1, v1));

                // bl, tl, br  and  br, tl, tr
                tris.Add(i); tris.Add(i + 2); tris.Add(i + 1);
                tris.Add(i + 1); tris.Add(i + 2); tris.Add(i + 3);
            }
        }
        private void AddTri(List<Vector3> verts, List<Vector2> uvs, List<int> tris,
                            Vector3 p0, Vector3 p1, Vector3 p2, Vector2 u0, Vector2 u1, Vector2 u2)
        {
            int i = verts.Count;
            verts.Add(p0); verts.Add(p1); verts.Add(p2);
            uvs.Add(u0); uvs.Add(u1); uvs.Add(u2);
            tris.Add(i); tris.Add(i + 1); tris.Add(i + 2);
        }

        private bool gravityOn = true;
        private TextMesh gravityLabel;
        private void ChangeTexture(int direction)
        {
            RefreshTextureList();
            textureIndex += direction;
            if (textureIndex >= textureFiles.Count) textureIndex = -1;
            if (textureIndex < -1) textureIndex = textureFiles.Count - 1;
            currentTexture = textureIndex >= 0 ? Path.GetFileName(textureFiles[textureIndex]) : "";
            ApplyLook();
            UpdateLabels();
        }
        private void ToggleGravity()
        {
            gravityOn = !gravityOn;
            ApplyGravity();
            UpdateLabels();
        }

        private void ApplyGravity()
        {
            if (cubeBody == null) return;
            cubeBody.useGravity = gravityOn;
            // Light air drag when gravity is off so thrown cubes slow down instead of flying forever
            cubeBody.linearDamping = gravityOn ? 0f : 0.5f;
            if (gravityOn && !cubeBody.isKinematic) cubeBody.WakeUp();
        }
        private void ResetCube()
        {
            if (heldBy != null) heldBy = null;
            SpawnCube();
        }
        private void ShowPage(int page)
        {
            mainPage.SetActive(page == 0);
            settingsPage.SetActive(page == 1);
            pressCooldown = 0.5f; // stops the same touch from pressing a button on the new page
            UpdateLabels();
        }

        private void ChangeThrow(float amount)
        {
            throwPower = Mathf.Clamp(throwPower + amount, 0.5f, 3f);
            UpdateLabels();
        }

        private void ChangeGrab(float amount)
        {
            grabDistance = Mathf.Clamp(grabDistance + amount, 0.1f, 0.8f);
            UpdateLabels();
        }

        private void ToggleHaptics()
        {
            hapticsOn = !hapticsOn;
            UpdateLabels();
        }

        private Texture2D GetGearTexture()
        {
            if (gearTex != null) return gearTex;

            const int n = 64;
            const int teeth = 8;
            gearTex = new Texture2D(n, n, TextureFormat.RGBA32, false);
            Vector2 c = new Vector2(n / 2f - 0.5f, n / 2f - 0.5f);

            for (int y = 0; y < n; y++)
            {
                for (int x = 0; x < n; x++)
                {
                    Vector2 p = new Vector2(x, y) - c;
                    float r = p.magnitude;
                    float ang = Mathf.Atan2(p.y, p.x);
                    float edge = Mathf.Cos(ang * teeth) > 0.1f ? 30f : 23f; // tooth or gap
                    bool filled = r < edge && r > 9f;                        // hole in the middle
                    gearTex.SetPixel(x, y, filled ? Color.white : new Color(0, 0, 0, 0));
                }
            }
            gearTex.filterMode = FilterMode.Bilinear;
            gearTex.Apply();
            return gearTex;
        }

        private void UpdateLabels()
        {
            if (sizeLabel != null) sizeLabel.text = "Size: " + Mathf.RoundToInt(cubeSize * 100f) + " cm";

            if (textureLabel != null)
            {
                string name = "Default";
                if (textureIndex >= 0 && textureIndex < textureFiles.Count)
                    name = Path.GetFileNameWithoutExtension(textureFiles[textureIndex]);
                if (name.Length > 12) name = name.Substring(0, 12);
                textureLabel.text = name;
            }

            if (gravityLabel != null) gravityLabel.text = "Gravity: " + (gravityOn ? "On" : "Off");
            if (shapeLabel != null) shapeLabel.text = shapeNames[shapeIndex];
            if (throwLabel != null) throwLabel.text = "Throw: " + throwPower.ToString("0.0") + "x";
            if (grabLabel != null) grabLabel.text = "Reach: " + Mathf.RoundToInt(grabDistance * 100f) + " cm";
            if (hapticLabel != null) hapticLabel.text = "Haptics: " + (hapticsOn ? "On" : "Off");
            if (hoopLabel != null) hoopLabel.text = HoopStatus(); 
            SaveSettings();
        }
        private void SaveSettings()
        {
            if (cfg == null) return;
            cfgSize.Value = cubeSize;
            cfgShape.Value = shapeIndex;
            cfgTexture.Value = currentTexture;
            cfgGravity.Value = gravityOn;
            cfgThrow.Value = throwPower;
            cfgGrab.Value = grabDistance;
            cfgHaptics.Value = hapticsOn;
            cfgHoop.Value = hoopOn;                             
        }

        // ---------- Menu building ----------

        private void BuildMenu()
        {
            if (menuRoot != null) Destroy(menuRoot);
            buttons.Clear();
            RefreshTextureList();

            menuRoot = new GameObject("CubeMenu");

            // Shared background
            GameObject bg = GameObject.CreatePrimitive(PrimitiveType.Cube);
            Destroy(bg.GetComponent<Collider>());
            bg.transform.SetParent(menuRoot.transform, false);
            bg.transform.localScale = new Vector3(0.26f, 0.38f, 0.005f);
            bg.transform.localPosition = new Vector3(0f, 0f, 0.008f);
            bg.GetComponent<Renderer>().material = MakeMaterial(new Color(0.1f, 0.1f, 0.15f));

            mainPage = new GameObject("MainPage");
            mainPage.transform.SetParent(menuRoot.transform, false);
            settingsPage = new GameObject("SettingsPage");
            settingsPage.transform.SetParent(menuRoot.transform, false);

            // ----- Main page -----
            pageParent = mainPage.transform;

            MakeLabel("BIRD.png's SHAPE MENU", new Vector3(-0.03f, 0.15f, -0.004f));
            sizeLabel = MakeLabel("", new Vector3(0f, 0.09f, -0.004f));
            textureLabel = MakeLabel("", new Vector3(0f, 0.03f, -0.004f));
            shapeLabel = MakeLabel("", new Vector3(0f, -0.03f, -0.004f));
            gravityLabel = MakeLabel("", new Vector3(-0.015f, -0.09f, -0.004f));
            MakeLabel("Respawn", new Vector3(0f, -0.15f, -0.004f));

            MakeButton("", new Vector3(0.09f, 0.15f, 0f), () => ShowPage(1), GetGearTexture());
            MakeButton("-", new Vector3(-0.09f, 0.09f, 0f), () => ChangeSize(-SizeStep));
            MakeButton("+", new Vector3(0.09f, 0.09f, 0f), () => ChangeSize(SizeStep));
            MakeButton("<", new Vector3(-0.09f, 0.03f, 0f), () => ChangeTexture(-1));
            MakeButton(">", new Vector3(0.09f, 0.03f, 0f), () => ChangeTexture(1));
            MakeButton("<", new Vector3(-0.09f, -0.03f, 0f), () => ChangeShape(-1));
            MakeButton(">", new Vector3(0.09f, -0.03f, 0f), () => ChangeShape(1));
            MakeButton("G", new Vector3(0.09f, -0.09f, 0f), ToggleGravity);
            MakeButton("R", new Vector3(0.09f, -0.15f, 0f), ResetCube);

            // ----- Settings page -----
            pageParent = settingsPage.transform;

            MakeLabel("SETTINGS", new Vector3(0f, 0.15f, -0.004f));
            throwLabel = MakeLabel("", new Vector3(0f, 0.10f, -0.004f));
            grabLabel = MakeLabel("", new Vector3(0f, 0.04f, -0.004f));
            hapticLabel = MakeLabel("", new Vector3(-0.015f, -0.02f, -0.004f));
            hoopLabel = MakeLabel("", new Vector3(-0.015f, -0.08f, -0.004f));
            MakeLabel("Back", new Vector3(0f, -0.15f, -0.004f));

            MakeButton("-", new Vector3(-0.09f, 0.10f, 0f), () => ChangeThrow(-0.1f));
            MakeButton("+", new Vector3(0.09f, 0.10f, 0f), () => ChangeThrow(0.1f));
            MakeButton("-", new Vector3(-0.09f, 0.04f, 0f), () => ChangeGrab(-0.05f));
            MakeButton("+", new Vector3(0.09f, 0.04f, 0f), () => ChangeGrab(0.05f));
            MakeButton("H", new Vector3(0.09f, -0.02f, 0f), ToggleHaptics);
            MakeButton("O", new Vector3(0.09f, -0.08f, 0f), ToggleHoop);
            MakeButton("<", new Vector3(-0.09f, -0.15f, 0f), () => ShowPage(0));

            ShowPage(0);
            menuRoot.SetActive(false);
        }

        private TextMesh MakeLabel(string text, Vector3 localPos)
        {
            GameObject go = new GameObject("Label");
            go.transform.SetParent(pageParent, false);
            go.transform.localPosition = localPos;

            TextMesh tm = go.AddComponent<TextMesh>();
            Font font = null;
            try { font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf"); } catch { }
            if (font == null) { try { font = Resources.GetBuiltinResource<Font>("Arial.ttf"); } catch { } }
            if (font != null)
            {
                tm.font = font;
                go.GetComponent<MeshRenderer>().sharedMaterial = font.material;
            }
            tm.text = text;
            tm.fontSize = 48;
            tm.characterSize = TextScale;
            tm.anchor = TextAnchor.MiddleCenter;
            tm.alignment = TextAlignment.Center;
            tm.color = Color.white;
            return tm;
        }

        private void MakeButton(string label, Vector3 localPos, Action onPress, Texture2D icon = null)
        {
            GameObject b = GameObject.CreatePrimitive(PrimitiveType.Cube);
            Destroy(b.GetComponent<Collider>());
            b.transform.SetParent(pageParent, false);
            b.transform.localPosition = localPos;
            b.transform.localScale = new Vector3(0.045f, 0.04f, 0.01f);

            Color c = new Color(0.2f, 0.45f, 0.9f);
            Renderer r = b.GetComponent<Renderer>();
            r.material = MakeMaterial(c);

            if (icon != null)
            {
                GameObject q = GameObject.CreatePrimitive(PrimitiveType.Quad);
                Destroy(q.GetComponent<Collider>());
                q.transform.SetParent(pageParent, false);
                q.transform.localPosition = localPos + new Vector3(0f, 0f, -0.008f);
                q.transform.localScale = Vector3.one * 0.034f;

                Shader s = Shader.Find("Sprites/Default");
                Material m = s != null ? new Material(s) : MakeMaterial(Color.white);
                m.mainTexture = icon;
                m.color = Color.white;
                q.GetComponent<Renderer>().material = m;
            }
            else
            {
                MakeLabel(label, localPos + new Vector3(0f, 0f, -0.008f));
            }

            buttons.Add(new MenuButton { go = b, rend = r, onPress = onPress, baseColor = c });
        }

        // ---------- Update ----------

        private void Update()
        {
            if (!inModdedRoom) return;

            Transform rightHand = GTPlayer.Instance.RightHand.controllerTransform;
            Transform leftHand = GTPlayer.Instance.LeftHand.controllerTransform;

            UpdateMenu(rightHand, leftHand);
            UpdateHoop(rightHand, leftHand);

            if (cube == null) return;

            bool rightGrip = ControllerInputPoller.instance.rightGrab;
            bool leftGrip = ControllerInputPoller.instance.leftGrab;

            if (heldBy == null)
            {
                if (rightGrip && !rightWasGripping && IsNear(rightHand))
                    StartGrab(rightHand);
                else if (leftGrip && !leftWasGripping && IsNear(leftHand))
                    StartGrab(leftHand);
            }
            else
            {
                bool stillGripping = (heldBy == rightHand) ? rightGrip : leftGrip;

                handVelocity = (heldBy.position - lastHandPos) / Time.deltaTime;
                lastHandPos = heldBy.position;

                if (stillGripping)
                {
                    cube.transform.position = heldBy.position;
                    cube.transform.rotation = heldBy.rotation;
                }
                else
                {
                    Release();
                }
            }

            rightWasGripping = rightGrip;
            leftWasGripping = leftGrip;
        }

        private void UpdateMenu(Transform rightHand, Transform leftHand)
        {
            if (menuRoot == null) return;

            // Toggle with the left Y button (secondary button)
            bool yPressed = ControllerInputPoller.instance.leftControllerSecondaryButton;
            if (yPressed && !yWasPressed)
            {
                menuOpen = !menuOpen;
                menuRoot.SetActive(menuOpen);
                Logger.LogInfo("Grabbable Cube: Y pressed, menuOpen = " + menuOpen);
                if (menuOpen) { RefreshTextureList(); UpdateLabels(); }
            }
            yWasPressed = yPressed;
            
            if (!menuOpen) return;

            // Float above the left hand, facing the player
            Transform head = GTPlayer.Instance.headCollider.transform;
            menuRoot.transform.position = leftHand.position + Vector3.up * 0.12f;
            menuRoot.transform.rotation = Quaternion.LookRotation(menuRoot.transform.position - head.position);

            pressCooldown -= Time.deltaTime;

            // Poke buttons with the right hand
            foreach (MenuButton b in buttons)
            {
                if (!b.go.activeInHierarchy) continue;
                bool near = Vector3.Distance(rightHand.position, b.go.transform.position) < 0.045f;
                b.rend.material.color = near ? Color.white : b.baseColor;

                if (near && pressCooldown <= 0f)
                {
                    pressCooldown = 0.3f;
                    b.onPress();
                    if (hapticsOn) 
                    { 
                        InputDevice dev = InputDevices.GetDeviceAtXRNode(XRNode.RightHand);
                        dev.SendHapticImpulse(0, 0.4f, 0.1f);
                    }
                }
            }
        }
        // ---------- Hoop ----------

        private string HoopStatus()
        {
            if (!hoopOn) return "Hoop: Off";
            if (hoopState == 1) return "Hoop: Loading";
            if (hoopState == 3) return "Hoop: Error";
            return "Hoop: On";
        }

        private void ToggleHoop()
        {
            hoopOn = !hoopOn;
            if (hoopOn)
            {
                if (hoopState == 3) hoopState = 0;   // allow a retry
                EnsureHoopFiles();
            }
            else
            {
                DestroyHoop();
            }
            UpdateLabels();
        }

        private void DestroyHoop()
        {
            if (hoop != null) Destroy(hoop);
            hoop = null;
            hoopRenderers = null;
            hoopHeldBy = null;
        }

        private bool HoopFilesExist()
        {
            foreach (string f in HoopFiles)
                if (!File.Exists(Path.Combine(hoopFolder, f))) return false;
            return true;
        }

        private void EnsureHoopFiles()
        {
            if (hoopState == 1 || hoopState == 2) return;

            if (HoopFilesExist()) { hoopState = 2; return; }

            if (hoopUrl.Contains("YOUR_NAME"))
            {
                hoopError = "Set DownloadUrl in the config file (or copy the Hoop_* files into " + hoopFolder + ")";
                hoopState = 3;
                return;
            }

            hoopState = 1;
            string baseUrl = hoopUrl.EndsWith("/") ? hoopUrl : hoopUrl + "/";
            string folder = hoopFolder;

            // Download on a background thread so the game doesn't freeze
            Thread t = new Thread(() =>
            {
                try
                {
                    DownloadGitHubFolder(HoopFolderApi, folder);
                    hoopState = HoopFilesExist() ? 2 : 3;
                    if (hoopState == 3) hoopError = "Download finished but some Hoop_* files are missing";
                }
                catch (Exception e)
                {
                    hoopError = e.Message;
                    hoopState = 3;
                }
            });
            t.IsBackground = true;
            t.Start();
        }

        private Mesh LoadObj(string path)
        {
            CultureInfo ci = CultureInfo.InvariantCulture;
            List<Vector3> pos = new List<Vector3>();
            List<Vector2> tc = new List<Vector2>();
            List<Vector3> verts = new List<Vector3>();
            List<Vector2> uvs = new List<Vector2>();
            List<int> tris = new List<int>();

            foreach (string line in File.ReadAllLines(path))
            {
                if (line.StartsWith("v "))
                {
                    string[] p = line.Split(' ');
                    pos.Add(new Vector3(float.Parse(p[1], ci), float.Parse(p[2], ci), float.Parse(p[3], ci)));
                }
                else if (line.StartsWith("vt "))
                {
                    string[] p = line.Split(' ');
                    tc.Add(new Vector2(float.Parse(p[1], ci), float.Parse(p[2], ci)));
                }
                else if (line.StartsWith("f "))
                {
                    string[] p = line.Split(' ');
                    for (int k = 1; k <= 3; k++)
                    {
                        string[] c = p[k].Split('/');
                        verts.Add(pos[int.Parse(c[0]) - 1]);
                        uvs.Add(tc[int.Parse(c[1]) - 1]);
                        tris.Add(verts.Count - 1);
                    }
                }
            }

            // Add every triangle again, reversed, so the hoop is visible from both sides
            int n = tris.Count;
            for (int i = 0; i < n; i += 3)
            {
                tris.Add(tris[i]); tris.Add(tris[i + 2]); tris.Add(tris[i + 1]);
            }

            Mesh mesh = new Mesh();
            mesh.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32;
            mesh.SetVertices(verts);
            mesh.SetUVs(0, uvs);
            mesh.SetTriangles(tris, 0);
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            return mesh;
        }

        private Material MakeTexturedMaterial(Texture2D tex, bool transparent)
        {
            string[] candidates = transparent
                ? new[] { "Sprites/Default", "Unlit/Transparent", "Universal Render Pipeline/Unlit" }
                : new[] { "Unlit/Texture", "Universal Render Pipeline/Unlit", "Standard", "Sprites/Default" };

            foreach (string name in candidates)
            {
                Shader s = Shader.Find(name);
                if (s == null) continue;
                Material m = new Material(s);
                if (m.HasProperty("_MainTex") || m.HasProperty("_BaseMap"))
                {
                    m.color = Color.white;
                    if (m.HasProperty("_MainTex")) m.SetTexture("_MainTex", tex);
                    if (m.HasProperty("_BaseMap")) m.SetTexture("_BaseMap", tex);
                    return m;
                }
                Destroy(m);
            }
            return MakeMaterial(Color.white);
        }

        private GameObject MakeHoopPart(string part, bool transparent)
        {
            GameObject go = new GameObject(part);
            go.transform.SetParent(hoop.transform, false);
            go.AddComponent<MeshFilter>().sharedMesh = LoadObj(Path.Combine(hoopFolder, "Hoop_" + part + ".obj"));
            Texture2D tex = LoadTexture(Path.Combine(hoopFolder, "Hoop_" + part + ".png"));
            go.AddComponent<MeshRenderer>().sharedMaterial = MakeTexturedMaterial(tex, transparent);
            return go;
        }

        private void BuildHoop()
        {
            DestroyHoop();

            hoop = new GameObject("GrabbableHoop");
            hoop.transform.localScale = Vector3.one * hoopScale;

            GameObject back = MakeHoopPart("Back", false);
            GameObject rim = MakeHoopPart("Rim", false);
            MakeHoopPart("Net", true);   // visual only, no collider

            // Collision: backboard (box) and rim (mesh). Rim is non-convex on purpose so the ball can fall through the ring.
            Mesh backMesh = back.GetComponent<MeshFilter>().sharedMesh;
            BoxCollider box = back.AddComponent<BoxCollider>();
            box.center = backMesh.bounds.center;
            box.size = backMesh.bounds.size;

            MeshCollider mc = rim.AddComponent<MeshCollider>();
            mc.sharedMesh = rim.GetComponent<MeshFilter>().sharedMesh;

            hoopRenderers = hoop.GetComponentsInChildren<Renderer>();

            // Spawn in front of you with the rim near head height, facing you
            Transform head = GTPlayer.Instance.headCollider.transform;
            Vector3 flat = Vector3.ProjectOnPlane(head.forward, Vector3.up);
            flat = flat.sqrMagnitude < 0.001f ? Vector3.forward : flat.normalized;
            hoop.transform.position = head.position + flat * 1.8f + Vector3.down * 0.2f;
            hoop.transform.rotation = Quaternion.LookRotation(-flat);

            Logger.LogInfo("Grabbable Cube: hoop built");
        }

        private bool CanGrabHoop(Transform hand)
        {
            // The cube wins if your hand is on it
            if (cube != null && (heldBy != null || IsNear(hand))) return false;

            float sqr = grabDistance * grabDistance;
            foreach (Renderer r in hoopRenderers)
                if (r.bounds.SqrDistance(hand.position) < sqr) return true;
            return false;
        }

        private void UpdateHoop(Transform rightHand, Transform leftHand)
        {
            if (hoopLabel != null)
            {
                string s = HoopStatus();
                if (hoopLabel.text != s) hoopLabel.text = s;
            }

            if (!hoopOn) return;

            // Log download errors on the main thread
            if (hoopState == 3 && hoopError != null)
            {
                Logger.LogError("Grabbable Cube: hoop download failed: " + hoopError);
                hoopError = null;
            }

            if (hoop == null)
            {
                if (hoopState == 2)
                {
                    try { BuildHoop(); }
                    catch (Exception e)
                    {
                        Logger.LogError("Grabbable Cube: hoop build failed: " + e);
                        hoopOn = false;
                        DestroyHoop();
                    }
                }
                return;
            }

            bool rg = ControllerInputPoller.instance.rightGrab;
            bool lg = ControllerInputPoller.instance.leftGrab;

            if (hoopHeldBy == null)
            {
                if (rg && !hoopRightWas && CanGrabHoop(rightHand)) StartHoopGrab(rightHand);
                else if (lg && !hoopLeftWas && CanGrabHoop(leftHand)) StartHoopGrab(leftHand);
            }
            else
            {
                bool still = (hoopHeldBy == rightHand) ? rg : lg;
                if (still)
                {
                    hoop.transform.position = hoopHeldBy.TransformPoint(hoopGrabOffset);
                    hoop.transform.rotation = Quaternion.Euler(0f, hoopHeldBy.eulerAngles.y + hoopYawOffset, 0f);
                }
                else
                {
                    hoopHeldBy = null;   // let go: the hoop just stays where it is
                }
            }

            hoopRightWas = rg;
            hoopLeftWas = lg;
        }

        private void StartHoopGrab(Transform hand)
        {
            hoopHeldBy = hand;
            hoopGrabOffset = hand.InverseTransformPoint(hoop.transform.position);
            hoopYawOffset = hoop.transform.eulerAngles.y - hand.eulerAngles.y;
        }
        // ---------- Grabbing ----------

        private bool IsNear(Transform hand)
        {
            return Vector3.Distance(hand.position, cube.transform.position) < grabDistance + cubeSize * 0.5f;
        }

        private void StartGrab(Transform hand)
        {
            heldBy = hand;
            lastHandPos = hand.position;
            handVelocity = Vector3.zero;
            cubeBody.isKinematic = true;
            cubeCollider.isTrigger = true;
        }

        private void Release()
        {
            cubeBody.isKinematic = false;
            cubeCollider.isTrigger = false;
            cubeBody.linearVelocity = handVelocity * throwPower;
            heldBy = null;
        }

        private bool GetButton(XRNode node, InputFeatureUsage<bool> usage)
        {
            InputDevice device = InputDevices.GetDeviceAtXRNode(node);
            bool pressed;
            return device.TryGetFeatureValue(usage, out pressed) && pressed;
        }
    }
}
