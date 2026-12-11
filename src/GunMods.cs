using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text.Json;
using HarmonyLib;
using UnityEngine;

namespace DereliktVR
{
    // Replacement gun models with a removable magazine, read from glTF files in the plugin's
    // "guns" folder. Weapon_Pistol_VR.gltf applies to the Weapon_Pistol object, and so on.
    // Each file holds three nodes, matched by name:
    //   <name>          the gun body, replacing the original gun's meshes
    //   <name>_clip     the magazine
    //   <name>_socket   a mesh-less node where the magazine's centre sits when seated; its
    //                   local -Y is the way the magazine slides out
    // Coordinates are the gun's own space as the OBJ export writes it (Unity X negated);
    // UVs follow glTF (V down).
    //
    // Reloading: the reload button drops the magazine, or the off hand grips it and pulls it
    // out. A magazine out of the gun keeps its rounds, in the hand or lying where it fell (grip
    // it to pick it up), and gives exactly those back when seated. A fresh one is taken by
    // gripping with the off hand at your side; it is filled from the reserve when seated
    // by the game's own reload (run instantly). The gun does not fire while its magazine is out.
    static class GunMods
    {
        const float SeatDistance = 0.07f;
        const float SeatAngle = 55f;
        const int Fresh = -1;               // rounds of a magazine not yet loaded (filled from the reserve)
        const float LooseGrabDistance = 0.06f; // hand to a loose magazine's surface
        const float FreshLinger = 1f;       // seconds a dropped fresh magazine stays on the floor
        const float EmptyLinger = 3f;       // seconds an empty magazine stays on the floor
        const float FallLimit = 6f;
        const float GrabDistance = 0.05f;   // hand to the seated magazine's surface, to start a pull
        const float PullOut = 0.05f;        // slide distance at which the magazine comes free
        const float PullBreak = 0.12f;      // or any hand movement this far from the grab point
        const float ClearDistance = 0.12f;  // a pulled magazine must get this far from the well before it can seat
        const int DrumSlots = 6;
        const float DrumStep = 360f / DrumSlots;
        const float DrumFriction = 1.6f;    // spin slows by this rate (1/s)
        const float DrumSettleSpeed = 40f;  // below this (degrees/s) the drum settles into a slot
        const float BrushMargin = 0.06f;    // hand this close to the drum's surface brushes it
        const float BrushMinSpeed = 0.25f;  // and moving at least this fast (m/s) across it
        const float FlyInstallDistance = 0.15f; // a flying magazine this close to the well goes in
        const float PullClick = 0.006f;     // how far a pulled magazine moves before it clicks free
        const float WellTolerance = 0.025f; // a magazine this close to the well's line, and
        const float WellAngle = 30f;        // this square to it, goes in instead of hitting the gun
        const float MinGroundUp = 0.5f;     // surfaces facing up at least this much hold a magazine
        const float Bounce = 0.35f;
        const float GravityRange = 10f;      // gravity glove: how far a magazine can be pulled from
        const float GravityAngle = 35f;     // and how close to the pointing line it must be,
        const float GravityRadius = 0.6f;   // or this close to it (generous for far magazines)
        const float HopHeight = 0.06f;      // a gripped magazine lifts off the floor this much
        const float SteerStart = 0.12f;     // fraction of the flight after which it steers to the moving hand
        const float FlickCarry = 0.6f;      // share of the flick's sideways motion the magazine takes on
        const float TumbleSpeed = 420f;     // degrees per second of spin in flight
        const float BeneathRadius = 0.35f;  // magazines within this of straight below the hand,
        const float BeneathDepth = 1.8f;    // and up to this far down, are picked out without pointing
        const float CloseReach = 0.65f;     // magazines this close are picked out without aiming, and taken at once
        const float ThrowBoost = 1.1f;      // thrown magazines: the hand's velocity, a little more
        const float MaxThrowSpeed = 9f;
        const float FlickSpeed = 1.1f;      // hand speed back towards you (m/s) that throws it
        const float CatchDistance = 0.2f;   // a flying magazine this close to the gripping hand is caught
        const float NearGunMargin = 0.08f;
        const float BlockClearance = 0.25f; // gravity glove: hits this close to the magazine do not block it
        const float SideAngle = 35f;        // and no more than this far forward or back of straight out
        const float SideReach = 0.12f;      // a fresh magazine: the hand this far out to its side of the head  // the off hand this close to the gun does not point at magazines

        sealed class Model
        {
            public string Name;
            public Mesh Body;
            public Mesh Clip;
            public Vector3 SocketPosition;
            public Quaternion SocketRotation = Quaternion.identity;

            // A shotgun shell (ShotgunShells), handled like a magazine: Scale is its size
            // relative to its mesh, before the weapon size.
            public bool Shell;
            public float Scale = 1f;

            // Left-handed: the same gun mirrored left to right, built on first use.
            public Model Mirrored;

            // A magazine well off the centre line (the rifle's, on its left) makes the gun one-
            // sided; those are mirrored for left-handed play so the magazine faces the support
            // hand. Centred ones (the pistol's) are left as they are.
            public bool OneSided => Clip != null && Mathf.Abs(SocketPosition.x) > 0.01f;

            // The grenade launcher's "magazine" is a six-shot revolving drum about the barrel.
            public bool Revolving => Name.IndexOf("Grenade_Launcher", StringComparison.OrdinalIgnoreCase) >= 0;

            // Extra reach (metres) for gripping this magazine, seated or lying around. The
            // assault rifle's sits flat against the side of the gun and was hard to catch.
            // The pistol's is small and sits in the gun hand's fist: 2 cm more reach, as the rifle.
            public float GrabMargin => Name.IndexOf("Assault_Rifle", StringComparison.OrdinalIgnoreCase) >= 0
                || Name.IndexOf("Pistol", StringComparison.OrdinalIgnoreCase) >= 0 ? 0.02f : 0f;

            // How far back (towards the gun hand, along the barrel) the seated magazine's grab
            // box is moved. The controller's grip point sits in the handle, behind where the
            // hand is felt to be, so the rifle's magazine felt reachable only ahead of where
            // it is drawn.
            public float GrabShiftBack => Name.IndexOf("Assault_Rifle", StringComparison.OrdinalIgnoreCase) >= 0 ? 0.04f
                : Revolving ? 0.03f : 0f;

            // How far up (towards the gun) the seated magazine's grab box is moved. The rifle's
            // grips closed 11-15 cm above the magazine's centre, just past its reach; the ones
            // that took were at about 10 cm.
            public float GrabShiftUp => Name.IndexOf("Assault_Rifle", StringComparison.OrdinalIgnoreCase) >= 0 ? 0.04f
                : Revolving ? 0.03f : 0f;
        }

        // The mod's objects on one weapon instance.
        sealed class Fitted
        {
            public IntPtr Weapon;
            public Model Model;
            public Transform Root;
            public GameObject Body;
            public GameObject Clip;
            public Material Material;
            public int Layer;
            public bool Seated = true;
            public readonly List<Renderer> Hidden = new List<Renderer>();
            public AudioSource Audio;
            public bool Mirrored;

            // A revolving drum: its turn about the barrel (degrees), spin speed, and the slot it
            // is advancing to after a shot.
            public float DrumAngle;
            public float DrumSpeed;
            public float DrumTarget = float.NaN;
            public int DrumSlot;
            public int LastRounds = -1;
            // The game's own parts on the gun moved for a mirrored model, with where they were.
            public readonly List<KeyValuePair<Transform, Vector3>> Moved = new List<KeyValuePair<Transform, Vector3>>();
        }

        // A magazine out of the gun and out of the hand: falling, or lying where it landed.
        sealed class Loose
        {
            public GameObject Object;
            public Model Model;
            public int Rounds;
            public Weapons.WeaponType Type;
            public Vector3 Velocity;
            public bool Resting;
            public float Since;

            // Gravity glove: where it lay when gripped, and its flight.
            public Vector3 LiftFrom;
            public bool Flying;
            public float LaunchedAt;
            public float FlightTime;
            public Vector3 Spin;
        }

        static readonly Dictionary<string, Model> _models = new Dictionary<string, Model>(StringComparer.OrdinalIgnoreCase);
        static readonly Dictionary<IntPtr, Fitted> _fitted = new Dictionary<IntPtr, Fitted>();
        static readonly List<Loose> _loose = new List<Loose>();
        static bool _loaded;

        // A magazine held in the off hand, and which model it belongs to.
        static GameObject _held;
        static Model _heldModel;
        static Vector3 _heldPosition;
        static Quaternion _heldRotation = Quaternion.identity;
        // A magazine just pulled out cannot seat again until it has been taken clear of the well.
        static bool _heldArmed;
        static int _heldRounds = Fresh;
        static bool _heldFromSide;
        static Weapons.WeaponType _heldType;

        // A seated magazine being pulled out, and where the hand gripped it (gun space).
        static Fitted _pulling;
        static Vector3 _pullFrom;
        static IntPtr _lastWeapon;
        static bool _pullClicked;

        // Gravity glove: the magazine pointed at, the one gripped from afar, the one flying in.
        static Loose _target;
        static Loose _locked;
        static Loose _homing;
        static float _lockedAt;
        static Vector3 _handVelocity;
        static Vector3 _lastRaw;
        static bool _lastRawValid;
        static Vector3 _handNow;
        static bool _offGripWas;
        static float _dryClickAt;
        static float _completeReloadUntil;
        static MemberRef _reloadSequenceField;

        // True while the off hand holds a magazine: its grip is not steadying the gun.
        public static bool OffHandBusy => _held != null || _pulling != null || _locked != null;

        // True while the empty off hand points at a magazine lying around: a grip then is for
        // the gravity glove, not for steadying the gun.
        public static bool PointingAtMagazine => _target != null && _target.Object != null;

        // True when a hand at `hand` (world) would grab this gun's seated magazine.
        // How far a hand is beyond grabbing reach of the seated magazine (0 or less: on it);
        // infinity when there is none.
        // Beyond the magazine's reach, how much further the two-hand grip starts. The grenade
        // launcher's drum sits about the barrel, so its two-hand grip starts right at the drum.
        public static float TwoHandDeadZone(object weapon)
        {
            Fitted fitted = weapon is Component c && c != null && _fitted.TryGetValue(c.Pointer, out Fitted f) ? f : null;
            return fitted != null && fitted.Model.Revolving ? 0f : 0.03f;
        }

        public static float MagazineDistance(object weapon, Vector3 hand)
        {
            if (!(weapon is Component gun) || gun == null
                || !_fitted.TryGetValue(gun.Pointer, out Fitted fitted) || !fitted.Seated || fitted.Clip == null)
                return float.PositiveInfinity;
            return SeatedDistance(fitted, hand) - (GrabDistance + fitted.Model.GrabMargin);
        }

        // The seated magazine's grab box for the grab-zone display: its transform and mesh box,
        // the reach around it (metres) and the shift of the box.
        public static bool TryGetMagazineZone(object weapon, out Transform clip, out Bounds bounds, out float reach, out Vector3 shift)
        {
            clip = null;
            bounds = default;
            reach = 0f;
            shift = Vector3.zero;
            if (!(weapon is Component gun) || gun == null
                || !_fitted.TryGetValue(gun.Pointer, out Fitted fitted) || !fitted.Seated || fitted.Clip == null)
                return false;
            clip = fitted.Clip.transform;
            bounds = fitted.Model.Clip.bounds;
            reach = GrabDistance + fitted.Model.GrabMargin;
            // The hand is moved forward by the shift, which is the box moved back.
            shift = -fitted.Root.forward * (fitted.Model.GrabShiftBack * Size) + fitted.Root.up * (fitted.Model.GrabShiftUp * Size);
            return true;
        }

        static float SeatedDistance(Fitted fitted, Vector3 hand)
        {
            Vector3 probe = hand + fitted.Root.forward * (fitted.Model.GrabShiftBack * Size) - fitted.Root.up * (fitted.Model.GrabShiftUp * Size);
            return ToMagazine(fitted.Clip.transform, fitted.Model.Clip, probe);
        }

        // Where a hand is from the seated magazine's centre along the gun's axes, in cm, for
        // tuning the grab box from the log.
        public static string MagazineOffset(object weapon, Vector3 hand)
        {
            if (!(weapon is Component gun) || gun == null
                || !_fitted.TryGetValue(gun.Pointer, out Fitted fitted) || !fitted.Seated || fitted.Clip == null)
                return "";
            Vector3 centre = fitted.Clip.transform.TransformPoint(fitted.Model.Clip.bounds.center);
            Vector3 d = hand - centre;
            Transform r = fitted.Root;
            return " (hand " + (Vector3.Dot(d, r.forward) * 100f).ToString("0") + " cm ahead, "
                + (Vector3.Dot(d, r.up) * 100f).ToString("0") + " cm up, "
                + (Vector3.Dot(d, r.right) * 100f).ToString("0") + " cm right of the magazine centre)";
        }

        // Magazines out of the gun are drawn at the weapon size, like the gun.
        static float Size => Mathf.Clamp(Plugin.WeaponScale.Value, 0.25f, 3f);
        static Vector3 LooseScale => Vector3.one * Size;
        static Vector3 ScaleFor(Model model) => LooseScale * (model != null ? model.Scale : 1f);

        static Model _shellModel;
        static Model ShellModel()
        {
            if (_shellModel == null || _shellModel.Clip != ShotgunShells.Mesh)
                _shellModel = new Model { Name = ShotgunShells.Name, Clip = ShotgunShells.Mesh, Shell = true, Scale = ShotgunShells.MeshScale };
            return _shellModel;
        }

        // How a magazine (or shell) taken straight into the hand sits there.
        static void HoldPose(Model model, out Vector3 position, out Quaternion rotation)
        {
            if (model.Shell)
            {
                ShotgunShells.HeldPose(Size, out position, out rotation);
                return;
            }
            position = Vector3.zero;
            rotation = Quaternion.Euler(Plugin.GunPitch.Value, 0f, 0f) * model.SocketRotation;
        }

        public static bool NearMagazine(object weapon, Vector3 hand)
        {
            if (!(weapon is Component gun) || gun == null
                || !_fitted.TryGetValue(gun.Pointer, out Fitted fitted) || !fitted.Seated || fitted.Clip == null)
                return false;
            return MagazineDistance(weapon, hand) <= 0f;
        }

        static bool _silent;

        static bool NotificationPrefix()
        {
            if (!_silent)
                return true;
            Plugin.Log.LogInfo("Held back the pickup notice for rounds returned to the reserve.");
            return false;
        }

        static void PatchNotifications(Harmony harmony)
        {
            var prefix = new HarmonyMethod(typeof(GunMods), nameof(NotificationPrefix));
            string[][] targets =
            {
                new[] { "UI.NotificationUi", "ShowNotification" },
                new[] { "UI.NotificationUi", "ShowQueuedNotification" },
                new[] { "UI.NotificationUi", "ShowNewNotificationLine" },
                new[] { "NotificationHUDManager", "CreateNotification" },
                new[] { "MessageSystem.ShowNotificationMessage", "SetData" }
            };
            foreach (string[] t in targets)
            {
                try
                {
                    Type type = Il2.FindType(t[0]);
                    MethodInfo method = type != null ? AccessTools.Method(type, t[1]) : null;
                    if (method != null && !method.ReturnType.IsByRef && method.ReturnType == typeof(void))
                        harmony.Patch(method, prefix: prefix);
                }
                catch (Exception ex)
                {
                    Plugin.Log.LogWarning("Could not patch " + t[0] + "." + t[1] + ": " + ex.Message);
                }
            }
        }

        public static void Apply(Harmony harmony)
        {
            PatchNotifications(harmony);
            try
            {
                // Models are read on first use, once Unity is running; the fire patch only
                // acts on fitted guns.
                Type weapon = Il2.FindType("Weapons.Weapon");
                if (weapon == null)
                    return;
                Type[] types;
                try
                {
                    types = weapon.Assembly.GetTypes();
                }
                catch (ReflectionTypeLoadException load)
                {
                    types = load.Types;
                }

                const BindingFlags declared = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
                var prefix = new HarmonyMethod(typeof(GunMods), nameof(FirePrefix));
                for (int i = 0; i < types.Length; i++)
                {
                    Type type = types[i];
                    if (type == null || type.IsAbstract || !weapon.IsAssignableFrom(type))
                        continue;
                    MethodInfo fire = type.GetMethod("TryToFire", declared);
                    if (fire == null || fire.IsAbstract)
                        continue;
                    try
                    {
                        harmony.Patch(fire, prefix: prefix);
                    }
                    catch (Exception ex)
                    {
                        Plugin.Log.LogWarning("Could not patch " + type.Name + ".TryToFire for magazines: " + ex.Message);
                    }
                }
            }
            catch (Exception ex)
            {
                Plugin.Log.LogError("Gun models were not set up: " + ex.Message);
            }
        }

        static void Load()
        {
            if (_loaded)
                return;
            _loaded = true;
            string folder = Path.Combine(Path.GetDirectoryName(typeof(Plugin).Assembly.Location) ?? ".", "guns");
            if (!Directory.Exists(folder))
                return;
            foreach (string path in Directory.GetFiles(folder, "*_VR.gltf"))
            {
                try
                {
                    Model model = Read(path);
                    if (model != null)
                    {
                        _models[model.Name] = model;
                        Plugin.Log.LogInfo("Loaded gun model " + Path.GetFileName(path) + " for " + model.Name
                            + (model.Clip != null ? " with a removable magazine." : "."));
                    }
                }
                catch (Exception ex)
                {
                    Plugin.Log.LogWarning("Could not load gun model " + Path.GetFileName(path) + ": " + ex.Message);
                }
            }
        }

        // ---- glTF ----------------------------------------------------------------------

        // An affine transform in glTF space: rotation/scale columns and translation.
        struct Affine
        {
            public Vector3 X, Y, Z, T;

            public static Affine Identity => new Affine { X = Vector3.right, Y = Vector3.up, Z = Vector3.forward };

            public Vector3 Point(Vector3 p) => X * p.x + Y * p.y + Z * p.z + T;
            public Vector3 Direction(Vector3 d) => X * d.x + Y * d.y + Z * d.z;

            public Affine Then(Affine child)
            {
                return new Affine { X = Direction(child.X), Y = Direction(child.Y), Z = Direction(child.Z), T = Point(child.T) };
            }
        }

        static Model Read(string path)
        {
            string file = Path.GetFileNameWithoutExtension(path);
            string name = file.Substring(0, file.Length - "_VR".Length);
            using JsonDocument document = JsonDocument.Parse(File.ReadAllText(path));
            JsonElement root = document.RootElement;

            byte[][] buffers = ReadBuffers(root, Path.GetDirectoryName(path));
            JsonElement nodes = root.GetProperty("nodes");
            int count = nodes.GetArrayLength();
            var parent = new int[count];
            for (int i = 0; i < count; i++)
                parent[i] = -1;
            for (int i = 0; i < count; i++)
            {
                if (nodes[i].TryGetProperty("children", out JsonElement children))
                {
                    foreach (JsonElement child in children.EnumerateArray())
                        parent[child.GetInt32()] = i;
                }
            }

            int body = -1, clip = -1, socket = -1;
            for (int i = 0; i < count; i++)
            {
                string node = nodes[i].TryGetProperty("name", out JsonElement n) ? n.GetString() ?? "" : "";
                bool mesh = nodes[i].TryGetProperty("mesh", out _);
                if (node.EndsWith("_socket", StringComparison.OrdinalIgnoreCase))
                    socket = i;
                else if (mesh && node.EndsWith("_clip", StringComparison.OrdinalIgnoreCase))
                    clip = i;
                else if (mesh && body < 0)
                    body = i;
            }

            if (body < 0)
                throw new InvalidDataException("no gun body mesh");

            var model = new Model { Name = name };
            model.Body = BuildMesh(root, buffers, nodes[body], World(nodes, parent, body), Affine.Identity, name + "_body");
            if (clip >= 0 && socket >= 0)
            {
                Affine socketWorld = Mirror(World(nodes, parent, socket));
                Vector3 up = socketWorld.Y.normalized;
                Vector3 forward = socketWorld.Z.normalized;
                model.SocketPosition = socketWorld.T;
                model.SocketRotation = Quaternion.LookRotation(forward, up);
                model.Clip = BuildMesh(root, buffers, nodes[clip], World(nodes, parent, clip), socketWorld, name + "_clip");
            }
            else if (clip >= 0 || socket >= 0)
            {
                Plugin.Log.LogWarning(Path.GetFileName(path) + " needs both a _clip mesh and a _socket node for a removable magazine.");
            }

            return model;
        }

        static byte[][] ReadBuffers(JsonElement root, string folder)
        {
            JsonElement list = root.GetProperty("buffers");
            var buffers = new byte[list.GetArrayLength()][];
            for (int i = 0; i < buffers.Length; i++)
            {
                string uri = list[i].GetProperty("uri").GetString();
                if (uri.StartsWith("data:", StringComparison.Ordinal))
                    buffers[i] = Convert.FromBase64String(uri.Substring(uri.IndexOf(',') + 1));
                else
                    buffers[i] = File.ReadAllBytes(Path.Combine(folder, Uri.UnescapeDataString(uri)));
            }

            return buffers;
        }

        static Affine World(JsonElement nodes, int[] parent, int index)
        {
            Affine world = Local(nodes[index]);
            for (int p = parent[index]; p >= 0; p = parent[p])
                world = Local(nodes[p]).Then(world);
            return world;
        }

        static Affine Local(JsonElement node)
        {
            if (node.TryGetProperty("matrix", out JsonElement m))
            {
                float F(int i) => m[i].GetSingle();
                return new Affine
                {
                    X = new Vector3(F(0), F(1), F(2)),
                    Y = new Vector3(F(4), F(5), F(6)),
                    Z = new Vector3(F(8), F(9), F(10)),
                    T = new Vector3(F(12), F(13), F(14))
                };
            }

            Vector3 t = Vector3.zero, s = Vector3.one;
            Quaternion r = Quaternion.identity;
            if (node.TryGetProperty("translation", out JsonElement tr))
                t = new Vector3(tr[0].GetSingle(), tr[1].GetSingle(), tr[2].GetSingle());
            if (node.TryGetProperty("scale", out JsonElement sc))
                s = new Vector3(sc[0].GetSingle(), sc[1].GetSingle(), sc[2].GetSingle());
            if (node.TryGetProperty("rotation", out JsonElement ro))
                r = new Quaternion(ro[0].GetSingle(), ro[1].GetSingle(), ro[2].GetSingle(), ro[3].GetSingle());
            return new Affine { X = r * Vector3.right * s.x, Y = r * Vector3.up * s.y, Z = r * Vector3.forward * s.z, T = t };
        }

        // glTF space to the gun's Unity space: X negated on both sides (S A S).
        static Affine Mirror(Affine a)
        {
            static Vector3 S(Vector3 v) => new Vector3(-v.x, v.y, v.z);
            return new Affine { X = S(-a.X), Y = S(a.Y), Z = S(a.Z), T = S(a.T) };
        }

        // Builds a Unity mesh from a glTF node: vertices go through the node's transform in
        // glTF space, are mirrored into Unity's gun space, then into `space`'s local frame
        // (the socket for a magazine, so it can be placed by its socket pose).
        static Mesh BuildMesh(JsonElement root, byte[][] buffers, JsonElement node, Affine nodeWorld, Affine space, string name)
        {
            JsonElement primitives = root.GetProperty("meshes")[node.GetProperty("mesh").GetInt32()].GetProperty("primitives");
            var positions = new List<Vector3>();
            var normals = new List<Vector3>();
            var uvs = new List<Vector2>();
            var colors = new List<Color>();
            var triangles = new List<int>();
            Quaternion inverse = Quaternion.Inverse(Quaternion.LookRotation(space.Z.normalized, space.Y.normalized));
            bool hasNormals = true, hasUvs = true, hasColors = true;

            foreach (JsonElement primitive in primitives.EnumerateArray())
            {
                JsonElement attributes = primitive.GetProperty("attributes");
                int start = positions.Count;
                float[] p = Accessor(root, buffers, attributes.GetProperty("POSITION").GetInt32(), out int pc);
                int vertices = p.Length / pc;
                float[] n = attributes.TryGetProperty("NORMAL", out JsonElement na) ? Accessor(root, buffers, na.GetInt32(), out _) : null;
                float[] t = attributes.TryGetProperty("TEXCOORD_0", out JsonElement ta) ? Accessor(root, buffers, ta.GetInt32(), out _) : null;
                float[] c = attributes.TryGetProperty("COLOR_0", out JsonElement ca) ? Accessor(root, buffers, ca.GetInt32(), out int cc) : null;
                int colorWidth = c != null ? c.Length / vertices : 0;
                hasNormals &= n != null;
                hasUvs &= t != null;
                hasColors &= c != null;

                for (int i = 0; i < vertices; i++)
                {
                    Vector3 gltf = nodeWorld.Point(new Vector3(p[i * 3], p[i * 3 + 1], p[i * 3 + 2]));
                    Vector3 unity = new Vector3(-gltf.x, gltf.y, gltf.z);
                    positions.Add(inverse * (unity - space.T));
                    if (n != null)
                    {
                        Vector3 gn = nodeWorld.Direction(new Vector3(n[i * 3], n[i * 3 + 1], n[i * 3 + 2])).normalized;
                        normals.Add(inverse * new Vector3(-gn.x, gn.y, gn.z));
                    }

                    if (t != null)
                        uvs.Add(new Vector2(t[i * 2], 1f - t[i * 2 + 1]));
                    if (c != null)
                        colors.Add(new Color(c[i * colorWidth], c[i * colorWidth + 1], c[i * colorWidth + 2], colorWidth > 3 ? c[i * colorWidth + 3] : 1f));
                }

                int[] indices;
                if (primitive.TryGetProperty("indices", out JsonElement ia))
                {
                    float[] raw = Accessor(root, buffers, ia.GetInt32(), out _);
                    indices = new int[raw.Length];
                    for (int i = 0; i < raw.Length; i++)
                        indices[i] = (int)raw[i];
                }
                else
                {
                    indices = new int[vertices];
                    for (int i = 0; i < vertices; i++)
                        indices[i] = i;
                }

                // Mirroring flips the winding.
                for (int i = 0; i + 2 < indices.Length; i += 3)
                {
                    triangles.Add(start + indices[i]);
                    triangles.Add(start + indices[i + 2]);
                    triangles.Add(start + indices[i + 1]);
                }
            }

            var mesh = new Mesh { name = "DereliktVR." + name };
            mesh.hideFlags = HideFlags.DontUnloadUnusedAsset;
            mesh.vertices = positions.ToArray();
            if (hasNormals)
                mesh.normals = normals.ToArray();
            if (hasUvs)
                mesh.uv = uvs.ToArray();
            if (hasColors)
                mesh.colors = colors.ToArray();
            mesh.triangles = triangles.ToArray();
            if (!hasNormals)
                mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            return mesh;
        }

        // An accessor's values as floats (indices included), with its component count.
        static float[] Accessor(JsonElement root, byte[][] buffers, int index, out int components)
        {
            JsonElement accessor = root.GetProperty("accessors")[index];
            JsonElement view = root.GetProperty("bufferViews")[accessor.GetProperty("bufferView").GetInt32()];
            byte[] buffer = buffers[view.GetProperty("buffer").GetInt32()];
            int offset = (view.TryGetProperty("byteOffset", out JsonElement vo) ? vo.GetInt32() : 0)
                + (accessor.TryGetProperty("byteOffset", out JsonElement ao) ? ao.GetInt32() : 0);
            int count = accessor.GetProperty("count").GetInt32();
            int type = accessor.GetProperty("componentType").GetInt32();
            bool normalized = accessor.TryGetProperty("normalized", out JsonElement nz) && nz.GetBoolean();
            components = accessor.GetProperty("type").GetString() switch
            {
                "SCALAR" => 1,
                "VEC2" => 2,
                "VEC3" => 3,
                "VEC4" => 4,
                _ => throw new InvalidDataException("unsupported accessor type")
            };
            int size = type switch { 5126 => 4, 5125 => 4, 5123 => 2, 5122 => 2, 5121 => 1, 5120 => 1, _ => throw new InvalidDataException("unsupported component type " + type) };
            int stride = view.TryGetProperty("byteStride", out JsonElement bs) ? bs.GetInt32() : size * components;
            var values = new float[count * components];
            for (int i = 0; i < count; i++)
            {
                for (int k = 0; k < components; k++)
                {
                    int at = offset + i * stride + k * size;
                    float v = type switch
                    {
                        5126 => BitConverter.ToSingle(buffer, at),
                        5125 => BitConverter.ToUInt32(buffer, at),
                        5123 => normalized ? BitConverter.ToUInt16(buffer, at) / 65535f : BitConverter.ToUInt16(buffer, at),
                        5122 => normalized ? Math.Max(BitConverter.ToInt16(buffer, at) / 32767f, -1f) : BitConverter.ToInt16(buffer, at),
                        5121 => normalized ? buffer[at] / 255f : buffer[at],
                        _ => normalized ? Math.Max((sbyte)buffer[at] / 127f, -1f) : (sbyte)buffer[at]
                    };
                    values[i * components + k] = v;
                }
            }

            return values;
        }

        // ---- In game -------------------------------------------------------------------

        // The object the gun space is relative to: the Weapon_* object at or above the weapon
        // component, or the first one below it.
        static Transform GunRoot(Component weapon)
        {
            for (Transform t = weapon.transform; t != null; t = t.parent)
            {
                if (t.name.StartsWith("Weapon_", StringComparison.Ordinal))
                    return t;
            }

            var children = weapon.GetComponentsInChildren<Transform>(true);
            for (int i = 0; i < children.Length; i++)
            {
                if (children[i].name.StartsWith("Weapon_", StringComparison.Ordinal))
                    return children[i];
            }

            return null;
        }

        static readonly HashSet<IntPtr> _checked = new HashSet<IntPtr>();

        static Fitted Fit(object weapon)
        {
            Load();
            if (_models.Count == 0 || !(weapon is Component gun) || gun == null)
                return null;
            IntPtr pointer = gun.Pointer;
            bool? carrySeated = null;
            if (_fitted.TryGetValue(pointer, out Fitted fitted))
            {
                if (fitted.Root != null && fitted.Body != null && fitted.Mirrored == WantMirror(_models.TryGetValue(fitted.Root.name, out Model current) ? current : null))
                    return fitted;
                // Gone, or the handedness changed: fitted again, magazine in or out as it was.
                carrySeated = fitted.Root != null ? fitted.Seated : (bool?)null;
                Unfit(fitted);
                _fitted.Remove(pointer);
                _checked.Remove(pointer);
            }

            if (!_checked.Add(pointer))
                return null;
            Transform root = GunRoot(gun);
            if (root == null || !_models.TryGetValue(root.name, out Model model))
                return null;

            bool mirrored = WantMirror(model);
            if (mirrored)
                model = MirrorOf(model);
            fitted = new Fitted { Weapon = pointer, Model = model, Root = root, Mirrored = mirrored, Seated = carrySeated ?? true };
            var renderers = root.GetComponentsInChildren<MeshRenderer>(true);
            for (int i = 0; i < renderers.Length; i++)
            {
                MeshRenderer renderer = renderers[i];
                if (renderer == null || UnderEffects(renderer.transform, root))
                    continue;
                if (fitted.Material == null)
                {
                    fitted.Material = renderer.sharedMaterial;
                    fitted.Layer = renderer.gameObject.layer;
                }

                fitted.Hidden.Add(renderer);
            }

            if (fitted.Material == null)
            {
                Plugin.Log.LogWarning("No gun mesh found under " + root.name + "; its VR model is not used.");
                return null;
            }

            fitted.Body = MakeObject("DereliktVR.Body", model.Body, fitted, root);
            if (model.Clip != null)
            {
                fitted.Clip = MakeObject("DereliktVR.Magazine", model.Clip, fitted, root);
                fitted.Clip.transform.localPosition = model.SocketPosition;
                fitted.Clip.transform.localRotation = model.SocketRotation;
            }

            if (mirrored)
                MirrorParts(fitted);
            _fitted[pointer] = fitted;
            Plugin.Log.LogInfo("Fitted the VR model on " + root.name + (mirrored ? ", mirrored for the left hand" : "") + " (" + fitted.Hidden.Count + " original mesh(es) hidden).");
            return fitted;
        }

        static bool UnderEffects(Transform t, Transform root)
        {
            for (; t != null && t != root; t = t.parent)
            {
                if (t.name.StartsWith("VFX", StringComparison.OrdinalIgnoreCase) || t.name.StartsWith("DereliktVR.", StringComparison.Ordinal))
                    return true;
            }

            return false;
        }

        static GameObject MakeObject(string name, Mesh mesh, Fitted fitted, Transform parent)
        {
            var go = new GameObject(name);
            go.layer = fitted.Layer;
            if (parent != null)
                go.transform.SetParent(parent, false);
            else
                go.transform.localScale = LooseScale;
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            MeshRenderer renderer = go.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = fitted.Material;
            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            return go;
        }

        // Called after the gun has been placed each frame.
        public static void Update(object weapon, int offHand, bool driving, bool holstered)
        {
            try
            {
                Tick(weapon, offHand, driving, holstered);
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning("Gun model update failed: " + ex.Message);
            }
        }

        static void Tick(object weapon, int offHand, bool driving, bool holstered)
        {
            UpdateLoose();
            UpdateMarker();
            IntPtr current = weapon is Component inHand ? inHand.Pointer : IntPtr.Zero;
            if (current != _lastWeapon)
            {
                _lastWeapon = current;
                CancelPull();
                if (_held != null)
                    LetGo(false);
            }

            Fitted fitted = Fit(weapon);
            if (fitted != null)
            {
                // The game can switch renderers back on (hiding and revealing the gun).
                for (int i = 0; i < fitted.Hidden.Count; i++)
                {
                    if (fitted.Hidden[i] != null && fitted.Hidden[i].enabled)
                        fitted.Hidden[i].enabled = false;
                }

                if (fitted.Clip != null && fitted.Clip.activeSelf != fitted.Seated)
                    fitted.Clip.SetActive(fitted.Seated);
                InstallFlying(fitted);
            }

            CompleteReload();

            if (!OpenXr.OpenXrControllers.TryRead(out OpenXr.ControllerHand left, out OpenXr.ControllerHand right))
                return;
            OpenXr.ControllerHand off = offHand == 0 ? left : right;
            bool grip = off.SqueezeHeld && driving && !Climbing.Active;
            bool pressed = grip && !_offGripWas;
            bool released = !grip && _offGripWas;
            _offGripWas = grip;

            bool tracked = off.GripValid && HeadPosePatch.TryMapTracked(off.GripPosition, off.GripRotation, out _, out _);
            Vector3 hand = default;
            Quaternion handRotation = Quaternion.identity;
            if (tracked)
                HeadPosePatch.TryMapTracked(off.GripPosition, off.GripRotation, out hand, out handRotation);
            TrackHandVelocity(off, tracked, hand);
            if (tracked)
                _handNow = hand;
            if (fitted != null && fitted.Model.Revolving)
            {
                DrumShots(fitted);
                Drum(fitted, tracked && !grip && _held == null && _pulling == null, hand, offHand);
            }

            if (!tracked || !driving)
            {
                if (released)
                    CancelPull();
                SetTarget(null, offHand);
                _locked = null;
                return;
            }

            if (_pulling != null)
            {
                Pull(fitted, offHand, hand, handRotation, released, holstered);
                return;
            }

            if (_held == null)
            {
                // A magazine flying to the hand is caught by holding the grip as it arrives.
                if (grip && _homing != null && _homing.Object != null && _loose.Contains(_homing)
                    && ToMagazine(_homing.Object.transform, _homing.Model.Clip, hand) <= CatchDistance)
                {
                    Loose caught = _homing;
                    _homing = null;
                    caught.Flying = false;
                    _loose.Remove(caught);
                    caught.Object.transform.localScale = ScaleFor(caught.Model);
                    HoldPose(caught.Model, out Vector3 caughtAt, out Quaternion caughtTurn);
                    Hold(caught.Object, caught.Model, caughtAt, caughtTurn, caught.Rounds, caught.Type);
                    _heldArmed = true;
                    SetTarget(null, offHand);
                    OpenXr.OpenXrControllers.Pulse(offHand, 0.05f, 0.7f);
                }
                else if (_locked != null)
                {
                    // Gravity glove: grip held on a magazine pointed at, flick the hand back
                    // and it flies to the hand.
                    if (!grip || _locked.Object == null || !_loose.Contains(_locked))
                    {
                        if (_locked.Object != null && _locked.Resting)
                            _locked.Object.transform.position = _locked.LiftFrom;
                        _locked = null;
                        SetTarget(null, offHand);
                        return;
                    }

                    Pulse(_locked);
                    if (_locked.Resting)
                    {
                        // Gripped from afar it hops up and hovers, wobbling, waiting for the flick.
                        float held = Time.unscaledTime - _lockedAt;
                        float lift = HopHeight * Mathf.Clamp01(held * 8f) + 0.01f * Mathf.Sin(held * 18f);
                        _locked.Object.transform.position = _locked.LiftFrom + Vector3.up * lift;
                    }

                    // The flick: the hand snapping back towards you along the line from the
                    // magazine, back against where it points, or up. A magazine at your feet
                    // lies below the hand, so the line alone missed a flick back towards you.
                    Vector3 toHand = hand - Centre(_locked);
                    Vector3 pointing = handRotation * Quaternion.Euler(Plugin.GunPitch.Value, 0f, 0f) * Vector3.forward;
                    Vector3 back = -pointing;
                    back.y = Mathf.Max(0f, back.y);
                    float flick = Mathf.Max(Vector3.Dot(_handVelocity, toHand.normalized),
                        Mathf.Max(back.sqrMagnitude > 1e-4f ? Vector3.Dot(_handVelocity, back.normalized) : 0f, _handVelocity.y / 1.1f));
                    if (flick >= FlickSpeed)
                    {
                        Plugin.Log.LogInfo("Gravity glove: flick " + flick.ToString("0.0") + " m/s, pulling it in from " + toHand.magnitude.ToString("0.00") + " m.");
                        Launch(_locked, hand, offHand, flick, _handVelocity);
                    }
                    return;
                }
                else if (!grip)
                {
                    // Pointing the empty off hand at a magazine lying around picks it out; at
                    // the pouch the pouch wins, so nothing on the floor is picked out.
                    bool atPouch = WantsPouch(weapon, fitted, holstered, off, offHand);
                    bool atGun = !holstered && (NearGun(weapon, hand) || ControllerPose.InBarrelZone(hand));
                    SetTarget(atPouch || atGun ? null : Aimed(hand, handRotation), offHand);
                    if (_target != null)
                        Pulse(_target);
                    return;
                }
                else if (!pressed)
                {
                    return;
                }
                else
                {
                    // A magazine lying (or falling) within reach is picked up as it lies; but a
                    // grip at your side while the gun needs a magazine is for the pouch, even with
                    // the old magazine just dropped there.
                    bool pouch = WantsPouch(weapon, fitted, holstered, off, offHand);
                    // The press went to the barrel (two hands): nothing else takes it.
                    if (ControllerPose.OffHandOnBarrel)
                    {
                        SetTarget(null, offHand);
                        return;
                    }
                    Loose loose = pouch ? null : NearestLoose(hand);
                    if (loose != null)
                    {
                        _loose.Remove(loose);
                        if (_homing == loose)
                            _homing = null;
                        Quaternion inverse = Quaternion.Inverse(handRotation);
                        Transform t = loose.Object.transform;
                        t.localScale = ScaleFor(loose.Model);
                        Vector3 at = inverse * (t.position - hand);
                        Quaternion turn = inverse * t.rotation;
                        if (loose.Model.Shell)
                            HoldPose(loose.Model, out at, out turn);
                        Hold(loose.Object, loose.Model, at, turn, loose.Rounds, loose.Type);
                        _heldArmed = false;
                        SetTarget(null, offHand);
                        OpenXr.OpenXrControllers.Pulse(offHand, 0.03f, 0.4f);
                    }
                    else if (fitted != null && fitted.Clip != null && !holstered && fitted.Seated
                        && SeatedDistance(fitted, hand) <= GrabDistance + fitted.Model.GrabMargin)
                    {
                        // Gripping the seated magazine starts pulling it out.
                        _pulling = fitted;
                        _pullClicked = false;
                        _pullFrom = fitted.Root.InverseTransformPoint(hand);
                        SetTarget(null, offHand);
                        OpenXr.OpenXrControllers.Pulse(offHand, 0.02f, 0.3f);
                        return;
                    }
                    else if (!pouch && _target != null && _target.Object != null && (Centre(_target) - hand).magnitude <= CloseReach)
                    {
                        // Close enough to reach: straight into the hand.
                        Loose taken = _target;
                        Plugin.Log.LogInfo("Gravity glove: took a magazine " + (Centre(taken) - hand).magnitude.ToString("0.00") + " m away straight into the hand.");
                        _loose.Remove(taken);
                        Forget(taken);
                        taken.Flying = false;
                        taken.Object.transform.localScale = ScaleFor(taken.Model);
                        HoldPose(taken.Model, out Vector3 takenAt, out Quaternion takenTurn);
                        Hold(taken.Object, taken.Model, takenAt, takenTurn, taken.Rounds, taken.Type);
                        _heldArmed = false;
                        OpenXr.OpenXrControllers.Pulse(offHand, 0.04f, 0.5f);
                    }
                    else if (!pouch && _target != null)
                    {
                        _locked = _target;
                        _locked.LiftFrom = _locked.Object.transform.position;
                        Plugin.Log.LogInfo("Gravity glove: gripped a magazine " + (Centre(_locked) - hand).magnitude.ToString("0.00") + " m away.");
                        _lockedAt = Time.unscaledTime;
                        OpenXr.OpenXrControllers.Pulse(offHand, 0.03f, 0.5f);
                        return;
                    }
                    else
                    {
                        // A fresh magazine from your side, for the gun in hand when its magazine
                        // is out, turned as it would sit in the gun if that hand held the gun:
                        // upright in the fist for a pistol grip, pointing right for a magazine
                        // that goes in from the left. Its rounds come from the reserve when it
                        // is seated.
                        Weapons.WeaponShotgun shotgun = ShotgunShells.AsShotgun(weapon);
                        if (shotgun != null)
                        {
                            // A shell from your side for the shotgun, its round out of the reserve.
                            if (holstered || !AtSide(off, offHand))
                                return;
                            GameObject shell = ShotgunShells.TakeFromPouch(shotgun, offHand, out Weapons.WeaponType shellType);
                            if (shell == null)
                                return;
                            Model shellModel = ShellModel();
                            HoldPose(shellModel, out Vector3 shellAt, out Quaternion shellTurn);
                            Hold(shell, shellModel, shellAt, shellTurn, 1, shellType);
                            goto Holding;
                        }
                        if (fitted == null || fitted.Clip == null || holstered || fitted.Seated || !AtSide(off, offHand))
                            return;
                        int fresh = FillFromReserve(fitted, out Weapons.WeaponType freshType);
                        if (fresh <= 0)
                        {
                            // Nothing left in the reserve: an empty grab.
                            OpenXr.OpenXrControllers.Pulse(offHand, 0.01f, 0.15f);
                            return;
                        }

                        Hold(MakeObject("DereliktVR.HeldMagazine", fitted.Model.Clip, fitted, null), fitted.Model,
                            Vector3.zero, Quaternion.Euler(Plugin.GunPitch.Value, 0f, 0f) * fitted.Model.SocketRotation, fresh, freshType);
                        _heldFromSide = true;
                        OpenXr.OpenXrControllers.Pulse(offHand, 0.03f, 0.4f);
                    }
                }
            }

            Holding:
            Quaternion rotation = handRotation * _heldRotation;
            Vector3 position = hand + handRotation * _heldPosition;
            position = KeepOutOfGun(fitted, position, rotation, offHand);
            _held.transform.SetPositionAndRotation(position, rotation);

            if (released)
            {
                if (AtSide(off, offHand))
                    Stash(offHand);
                else
                    LetGo(true);
                return;
            }

            if (_heldModel != null && _heldModel.Shell)
            {
                // A shell at the shotgun's loading port goes in.
                if (!holstered && ShotgunShells.TryInsert(weapon, _held.transform, offHand))
                {
                    UnityEngine.Object.Destroy(_held);
                    _held = null;
                    _heldModel = null;
                }
                return;
            }

            if (fitted == null || fitted.Seated || fitted.Model.Name != _heldModel.Name || holstered || fitted.Clip == null)
                return;
            Vector3 socketPosition = fitted.Root.TransformPoint(fitted.Model.SocketPosition);
            Quaternion socketRotation = fitted.Root.rotation * fitted.Model.SocketRotation;
            float fromSocket = (position - socketPosition).magnitude;
            if (!_heldArmed)
            {
                _heldArmed = fromSocket >= ClearDistance;
                return;
            }

            if (fromSocket > SeatDistance
                || Vector3.Angle(rotation * Vector3.up, socketRotation * Vector3.up) > SeatAngle)
                return;

            int rounds = _heldRounds;
            UnityEngine.Object.Destroy(_held);
            _held = null;
            _heldModel = null;
            fitted.Seated = true;
            fitted.Clip.SetActive(true);
            MagazineClick(fitted, true);
            OpenXr.OpenXrControllers.Pulse(offHand, 0.05f, 0.7f);
            OpenXr.OpenXrControllers.Pulse(1 - offHand, 0.05f, 0.5f);
            if (rounds == Fresh)
            {
                // A fresh magazine: the game's own reload fills the gun from the reserve.
                _completeReloadUntil = Time.unscaledTime + 0.5f;
                ControllerPose.Reload();
                CompleteReload();
            }
            else
            {
                Load(fitted, rounds);
            }
        }

        // The reload button on a gun with a removable magazine drops it instead of the game's
        // reload. Returns false when the game's reload should run as usual.
        public static bool Eject(object weapon, int gunHand)
        {
            Fitted fitted = Fit(weapon);
            if (fitted == null || fitted.Clip == null)
                return false;
            if (!fitted.Seated)
                return true;
            CancelPull();
            fitted.Seated = false;
            int rounds = Unload(fitted, out Weapons.WeaponType type);
            MagazineClick(fitted, false);
            GameObject drop = MakeObject("DereliktVR.DroppedMagazine", fitted.Model.Clip, fitted, null);
            drop.transform.SetPositionAndRotation(fitted.Clip.transform.position, fitted.Clip.transform.rotation);
            fitted.Clip.SetActive(false);
            Drop(drop, fitted.Model, rounds, type, fitted.Clip.transform.rotation * Vector3.down * 1.2f);
            OpenXr.OpenXrControllers.Pulse(gunHand, 0.03f, 0.4f);
            return true;
        }

        // The held magazine leaves the hand (let go, or the weapon switched). One taken from
        // your side and not yet used goes back into the pouch: it vanishes and its rounds return
        // to the reserve. Any other falls (thrown, if `thrown`, with the hand's velocity).
        // Let go at your side: back into the pouch. Its rounds return to the reserve (an empty
        // magazine just goes).
        static void Stash(int offHand)
        {
            if (_held == null)
                return;
            int rounds = Mathf.Max(0, _heldRounds);
            string what = _heldModel != null && _heldModel.Shell ? "shell" : "magazine";
            UnityEngine.Object.Destroy(_held);
            if (rounds > 0)
                Return(rounds, _heldType);
            Plugin.Log.LogInfo("Put a " + what + " with " + rounds + " round(s) back in the pouch.");
            _held = null;
            _heldModel = null;
            _heldFromSide = false;
            OpenXr.OpenXrControllers.Pulse(offHand, 0.03f, 0.35f);
        }

        static void LetGo(bool thrown)
        {
            if (_held == null)
                return;
            {
                // Dropped ammo stays dropped, fresh from the pouch or not: it lies where it
                // falls until picked up.
                Vector3 velocity = thrown ? Vector3.ClampMagnitude(_handVelocity * ThrowBoost, MaxThrowSpeed) : Vector3.zero;
                Loose dropped = Drop(_held, _heldModel, _heldRounds, _heldType, velocity);
                if (dropped != null && thrown)
                    dropped.Spin = UnityEngine.Random.onUnitSphere * Mathf.Min(720f, velocity.magnitude * 180f);
            }

            _held = null;
            _heldModel = null;
            _heldFromSide = false;
        }

        static void Hold(GameObject magazine, Model model, Vector3 position, Quaternion rotation, int rounds, Weapons.WeaponType type)
        {
            _heldFromSide = false;
            _held = magazine;
            _heldModel = model;
            _heldPosition = position;
            _heldRotation = rotation;
            _heldRounds = rounds;
            _heldType = type;
            _heldArmed = true;
        }

        // The magazine follows the hand out along the well; far enough out, it comes free in the
        // hand with the gun's rounds in it. Let go before that and it slides back in.
        static void Pull(Fitted fitted, int offHand, Vector3 hand, Quaternion handRotation, bool released, bool holstered)
        {
            Fitted pulling = _pulling;
            if (released || holstered || fitted != pulling || pulling.Root == null || pulling.Clip == null || !pulling.Seated)
            {
                CancelPull(true);
                return;
            }

            Vector3 moved = pulling.Root.InverseTransformPoint(hand) - _pullFrom;
            Vector3 outward = pulling.Model.SocketRotation * Vector3.down;
            float along = Vector3.Dot(moved, outward);

            // The catch lets go as soon as it starts to move: that is when it clicks.
            if (!_pullClicked && along >= PullClick)
            {
                _pullClicked = true;
                MagazineClick(pulling, false);
            }

            if (along < PullOut && moved.magnitude < PullBreak)
            {
                pulling.Clip.transform.localPosition = pulling.Model.SocketPosition + outward * Mathf.Clamp(along, 0f, PullOut);
                return;
            }

            Transform clip = pulling.Clip.transform;
            Quaternion inverse = Quaternion.Inverse(handRotation);
            GameObject magazine = MakeObject("DereliktVR.HeldMagazine", pulling.Model.Clip, pulling, null);
            magazine.transform.SetPositionAndRotation(clip.position, clip.rotation);
            Vector3 offset = inverse * (clip.position - hand);
            Quaternion turn = inverse * clip.rotation;
            CancelPull();
            pulling.Seated = false;
            pulling.Clip.SetActive(false);
            int rounds = Unload(pulling, out Weapons.WeaponType type);
            if (!_pullClicked)
                MagazineClick(pulling, false);
            _pullClicked = false;
            Hold(magazine, pulling.Model, offset, turn, rounds, type);
            _heldArmed = false;
            OpenXr.OpenXrControllers.Pulse(offHand, 0.04f, 0.6f);
        }

        // slidBack: let go part way out, so it slides home again (and clicks back in).
        static void CancelPull(bool slidBack = false)
        {
            Fitted pulling = _pulling;
            _pulling = null;
            if (pulling != null && pulling.Clip != null)
            {
                pulling.Clip.transform.localPosition = pulling.Model.SocketPosition;
                if (slidBack && _pullClicked)
                    MagazineClick(pulling, true);
            }

            _pullClicked = false;
        }

        // The magazine has left the gun: its rounds leave with it. Returns how many.
        static int Unload(Fitted fitted, out Weapons.WeaponType type)
        {
            type = default;
            try
            {
                var gun = new Weapons.Weapon(fitted.Weapon).TryCast<Weapons.RangeWeapon>();
                if (gun == null)
                    return 0;
                type = gun.WeaponType;
                int rounds = gun.CurrentAmmo;
                if (rounds <= 0)
                    return 0;
                gun.RemoveBullet(rounds);
                if (gun.CurrentAmmo > 0)
                    gun._currentAmmo = 0;
                Plugin.Log.LogInfo("Magazine out of " + fitted.Root.name + " with " + rounds + " round(s).");
                return rounds;
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning("Could not empty the gun: " + ex.Message);
                return 0;
            }
        }

        // A fresh magazine from your side: the game's own reload fills the (empty) gun from the
        // reserve, exactly as it would, and those rounds are then taken out into the magazine.
        static int FillFromReserve(Fitted fitted, out Weapons.WeaponType type)
        {
            type = default;
            try
            {
                var gun = new Weapons.Weapon(fitted.Weapon).TryCast<Weapons.RangeWeapon>();
                if (gun == null)
                    return 0;
                type = gun.WeaponType;
                _completeReloadUntil = Time.unscaledTime + 0.5f;
                ControllerPose.Reload();
                CompleteReload();
                int rounds = gun.CurrentAmmo;
                if (rounds <= 0)
                {
                    Plugin.Log.LogInfo("No reserve ammo for a fresh magazine for " + fitted.Root.name + ".");
                    return 0;
                }

                gun.RemoveBullet(rounds);
                if (gun.CurrentAmmo > 0)
                    gun._currentAmmo = 0;
                Plugin.Log.LogInfo("Fresh magazine for " + fitted.Root.name + " with " + rounds + " round(s) from the reserve.");
                return rounds;
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning("Could not fill a fresh magazine: " + ex.Message);
                return 0;
            }
        }

        // A used magazine seated: the gun gets exactly the rounds it holds.
        static void Load(Fitted fitted, int rounds)
        {
            try
            {
                var gun = new Weapons.Weapon(fitted.Weapon).TryCast<Weapons.RangeWeapon>();
                if (gun == null || rounds <= 0)
                    return;
                int before = gun.CurrentAmmo;
                gun.AddBullet(rounds);
                if (gun.CurrentAmmo != before + rounds)
                    gun._currentAmmo = before + rounds;
                Plugin.Log.LogInfo("Magazine into " + fitted.Root.name + " with " + rounds + " round(s); the gun has " + gun.CurrentAmmo + ".");
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning("Could not load the gun: " + ex.Message);
            }
        }

        // Rounds of a magazine that is gone for good (removed to make room, left behind in
        // another level, fallen out of the world) go back to the reserve.
        internal static void ReturnToReserve(int rounds, Weapons.WeaponType type) => Return(rounds, type);

        internal static Vector3 HandVelocity => _handVelocity;

        // Takes rounds out of the reserve (the ammo items in the inventory), without the
        // game's reload. Returns how many it took.
        internal static int TakeFromReserve(int rounds, Weapons.WeaponType type)
        {
            try
            {
                var inventory = GameData.GameDataContainer.PlayerInventory;
                if (inventory == null || rounds <= 0)
                    return 0;
                int before = inventory.GetAllShootsForWeapon(type);
                if (before <= 0)
                    return 0;
                rounds = Mathf.Min(rounds, before);
                string ammo = ItemDatabase.GetAmmoItemIdByType(Weapons.Weapon.GetAmmoType(type));
                _silent = true;
                try
                {
                    inventory.RemoveItem(ammo, rounds);
                }
                finally
                {
                    _silent = false;
                }
                int taken = before - inventory.GetAllShootsForWeapon(type);
                if (taken > rounds)
                {
                    // It took a whole stack: the rest goes back.
                    Return(taken - rounds, type);
                    taken = before - inventory.GetAllShootsForWeapon(type);
                }
                if (taken != rounds)
                    Plugin.Log.LogWarning("Taking " + rounds + " round(s) of " + ammo + " from the reserve took " + taken + ".");
                return Mathf.Max(0, taken);
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning("Could not take rounds from the reserve: " + ex.Message);
                return 0;
            }
        }

        static void Return(int rounds, Weapons.WeaponType type)
        {
            if (rounds <= 0)
                return;
            try
            {
                var inventory = GameData.GameDataContainer.PlayerInventory;
                if (inventory == null)
                    return;
                int before = inventory.GetAllShootsForWeapon(type);
                string ammo = ItemDatabase.GetAmmoItemIdByType(Weapons.Weapon.GetAmmoType(type));
                // Not a pickup: the game's "ASSAULT RIFLE (26)" pickup notice is held back.
                _silent = true;
                try
                {
                    inventory.DistributeAmmoOnPickup(ammo, rounds);
                    int missing = before + rounds - inventory.GetAllShootsForWeapon(type);
                    if (missing > 0)
                        inventory.TryAddItem(ammo, missing);
                }
                finally
                {
                    _silent = false;
                }
                Plugin.Log.LogInfo(rounds + " round(s) returned to the reserve (" + before + " -> "
                    + inventory.GetAllShootsForWeapon(type) + ").");
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning("Could not return magazine rounds: " + ex.Message);
            }
        }

        static bool WantsPouch(object weapon, Fitted fitted, bool holstered, OpenXr.ControllerHand off, int offHand)
        {
            if (!holstered && ShotgunShells.AsShotgun(weapon) != null)
                return AtSide(off, offHand);
            return fitted != null && fitted.Clip != null && !holstered && !fitted.Seated && AtSide(off, offHand);
        }

        // The off hand down and out to its own side (the magazine pouch), not reaching down in
        // front: that is for pointing at magazines on the floor.
        internal static bool AtSide(OpenXr.ControllerHand hand, int offHand)
        {
            if (!hand.GripValid || !OpenXr.OpenXrRuntime.TryGetRawPose(out Quaternion headRotation, out Vector3 head))
                return false;
            Vector3 offset = hand.GripPosition - head;
            if (-offset.y < Plugin.HolsterDrop.Value)
                return false;
            Vector3 right = headRotation * Vector3.right;
            right.y = 0f;
            if (right.sqrMagnitude < 1e-4f)
                return false;
            float side = Vector3.Dot(offset, right.normalized);
            if (offHand == 0 ? side > -SideReach : side < SideReach)
                return false;
            // And roughly straight out to the side, not forward or back of it.
            Vector3 flat = new Vector3(offset.x, 0f, offset.z);
            return Vector3.Angle(flat, offHand == 0 ? -right : right) <= SideAngle;
        }

        // The pouch zone in tracking space for the grab-zone display: the head, the way out to
        // the off hand's side, and the limits.
        internal static bool TryGetPouchZone(int offHand, out Vector3 head, out Vector3 side, out float drop, out float reach, out float angle)
        {
            side = Vector3.zero;
            drop = Plugin.HolsterDrop.Value;
            reach = SideReach;
            angle = SideAngle;
            if (!OpenXr.OpenXrRuntime.TryGetRawPose(out Quaternion headRotation, out head))
                return false;
            Vector3 right = headRotation * Vector3.right;
            right.y = 0f;
            if (right.sqrMagnitude < 1e-4f)
                return false;
            side = (offHand == 0 ? -right : right).normalized;
            return true;
        }

        // ---- Left-handed mirroring --------------------------------------------------------

        static bool WantMirror(Model model)
        {
            return model != null && model.OneSided && Plugin.SwapHands.Value;
        }

        // The model reflected across the gun's centre plane (X), magazine and socket included.
        static Model MirrorOf(Model model)
        {
            if (model.Mirrored != null)
                return model.Mirrored;
            Quaternion r = model.SocketRotation;
            model.Mirrored = new Model
            {
                Name = model.Name,
                Body = MirrorMesh(model.Body),
                Clip = model.Clip != null ? MirrorMesh(model.Clip) : null,
                SocketPosition = new Vector3(-model.SocketPosition.x, model.SocketPosition.y, model.SocketPosition.z),
                // S R S for the reflection S = diag(-1, 1, 1).
                SocketRotation = new Quaternion(r.x, -r.y, -r.z, r.w)
            };
            model.Mirrored.Mirrored = model;
            return model.Mirrored;
        }

        static Mesh MirrorMesh(Mesh source)
        {
            var mesh = UnityEngine.Object.Instantiate(source);
            mesh.name = source.name + ".Mirrored";
            mesh.hideFlags = HideFlags.DontUnloadUnusedAsset;
            Vector3[] vertices = mesh.vertices;
            for (int i = 0; i < vertices.Length; i++)
                vertices[i].x = -vertices[i].x;
            mesh.vertices = vertices;
            Vector3[] normals = mesh.normals;
            if (normals != null && normals.Length == vertices.Length)
            {
                for (int i = 0; i < normals.Length; i++)
                    normals[i].x = -normals[i].x;
                mesh.normals = normals;
            }

            // A reflection turns the faces inside out; the winding is reversed to match.
            int[] triangles = mesh.triangles;
            for (int i = 0; i + 2 < triangles.Length; i += 3)
            {
                int t = triangles[i + 1];
                triangles[i + 1] = triangles[i + 2];
                triangles[i + 2] = t;
            }

            mesh.triangles = triangles;
            mesh.RecalculateBounds();
            return mesh;
        }

        // The muzzle, its light and the casing spawner move to the mirrored side too, so the
        // flash leaves the barrel and casings fly out of the side the model shows.
        static readonly string[] MirroredParts = { "GunMuzzle", "Muzzle Light", "Casing_Spawner" };

        static void MirrorParts(Fitted fitted)
        {
            var transforms = fitted.Root.GetComponentsInChildren<Transform>(true);
            for (int i = 0; i < transforms.Length; i++)
            {
                Transform t = transforms[i];
                if (Array.IndexOf(MirroredParts, t.name) < 0)
                    continue;
                fitted.Moved.Add(new KeyValuePair<Transform, Vector3>(t, t.localPosition));
                t.localPosition = new Vector3(-t.localPosition.x, t.localPosition.y, t.localPosition.z);
            }
        }

        // Takes the mod's objects off a gun (when the handedness changes), restoring its parts.
        static void Unfit(Fitted fitted)
        {
            if (_pulling == fitted)
                CancelPull();
            for (int i = 0; i < fitted.Moved.Count; i++)
            {
                if (fitted.Moved[i].Key != null)
                    fitted.Moved[i].Key.localPosition = fitted.Moved[i].Value;
            }

            fitted.Moved.Clear();
            if (fitted.Body != null)
                UnityEngine.Object.Destroy(fitted.Body);
            if (fitted.Clip != null)
                UnityEngine.Object.Destroy(fitted.Clip);
            if (fitted.Audio != null)
                UnityEngine.Object.Destroy(fitted.Audio.gameObject);
        }

        // ---- Magazine against gun ---------------------------------------------------------

        // Shapes for Physics.ComputePenetration, which only tests enabled colliders but takes
        // the poses to test at, so they are parked far below the level where nothing can touch
        // them. (Colliders on the gun itself pushed the player around; the game's own gun
        // colliders are switched off for that.)
        static MeshCollider _bodyShape;
        static Mesh _bodyShapeMesh;
        static BoxCollider _magShape;
        static Mesh _magShapeMesh;
        static bool _shapesChecked;
        static bool _shapesWork;
        static bool _touching;
        static readonly Vector3 ParkedShapes = new Vector3(0f, -10000f, 0f);

        // The held magazine is pushed out of the gun's body, except when it lines up with the
        // magazine well and is going in.
        static Vector3 KeepOutOfGun(Fitted fitted, Vector3 position, Quaternion rotation, int offHand)
        {
            try
            {
                if (fitted == null || fitted.Root == null || fitted.Body == null || _heldModel == null || !EnsureShapes(fitted.Model, _heldModel))
                    return position;

                if (fitted.Model.Name == _heldModel.Name && !fitted.Seated)
                {
                    Quaternion socketRotation = fitted.Root.rotation * fitted.Model.SocketRotation;
                    Vector3 local = Quaternion.Inverse(socketRotation) * (position - fitted.Root.TransformPoint(fitted.Model.SocketPosition));
                    if (new Vector2(local.x, local.z).magnitude <= WellTolerance
                        && Vector3.Angle(rotation * Vector3.up, socketRotation * Vector3.up) <= WellAngle)
                    {
                        _touching = false;
                        return position;
                    }
                }

                Transform root = fitted.Root;
                _bodyShape.transform.localScale = root.lossyScale;
                bool touched = false;
                for (int i = 0; i < 3; i++)
                {
                    if (!Physics.ComputePenetration(_magShape, position, rotation, _bodyShape, root.position, root.rotation, out Vector3 direction, out float distance)
                        || distance <= 1e-4f)
                        break;
                    position += direction * (distance + 0.001f);
                    touched = true;
                }

                if (touched && !_touching)
                    OpenXr.OpenXrControllers.Pulse(offHand, 0.02f, 0.25f);
                _touching = touched;
                return position;
            }
            catch (Exception ex)
            {
                if (!_shapesChecked)
                    Plugin.Log.LogWarning("Magazine collision failed: " + ex.Message);
                _shapesChecked = true;
                _shapesWork = false;
                return position;
            }
        }

        static bool EnsureShapes(Model gun, Model magazine)
        {
            if (_shapesChecked && !_shapesWork)
                return false;
            if (_bodyShape == null)
            {
                var go = new GameObject("DereliktVR.GunShape");
                UnityEngine.Object.DontDestroyOnLoad(go);
                go.layer = 2;
                go.transform.position = ParkedShapes;
                _bodyShape = go.AddComponent<MeshCollider>();
                var mag = new GameObject("DereliktVR.MagazineShape");
                UnityEngine.Object.DontDestroyOnLoad(mag);
                mag.layer = 2;
                mag.transform.position = ParkedShapes + Vector3.right * 50f;
                _magShape = mag.AddComponent<BoxCollider>();
            }

            if (_bodyShapeMesh != gun.Body)
            {
                _bodyShapeMesh = gun.Body;
                _bodyShape.sharedMesh = gun.Body;
            }

            if (_magShape.transform.localScale != LooseScale)
                _magShape.transform.localScale = LooseScale;
            if (_magShapeMesh != magazine.Clip)
            {
                // A little smaller than the magazine, so it can sit snug against the gun.
                _magShapeMesh = magazine.Clip;
                Bounds b = magazine.Clip.bounds;
                _magShape.center = b.center;
                _magShape.size = b.size * 0.9f;
            }

            if (!_shapesChecked)
            {
                // Once: does the test work? The gun shape is its surface, so the magazine box
                // is put right on a point of it.
                _shapesChecked = true;
                Vector3 onSurface = gun.Body.vertices.Length > 0 ? gun.Body.vertices[0] : gun.Body.bounds.center;
                _shapesWork = Physics.ComputePenetration(_magShape, onSurface - _magShape.center, Quaternion.identity,
                    _bodyShape, Vector3.zero, Quaternion.identity, out _, out _);
                Plugin.Log.LogInfo("Magazine-gun collision " + (_shapesWork ? "works." : "is unavailable; magazines pass through guns."));
            }

            return _shapesWork;
        }

        // ---- Revolving drum ----------------------------------------------------------------

        // The drum spins when the empty off hand brushes across it, slows, and settles into one
        // of its six chambers; a shot turns it on one chamber.
        static void Drum(Fitted fitted, bool canBrush, Vector3 hand, int offHand)
        {
            if (fitted.Clip == null || !fitted.Seated)
                return;
            float dt = Time.deltaTime;
            Transform drum = fitted.Clip.transform;

            if (canBrush && float.IsNaN(fitted.DrumTarget))
            {
                Vector3 axis = drum.forward;
                Bounds bounds = fitted.Model.Clip.bounds;
                Vector3 centre = drum.TransformPoint(bounds.center);
                Vector3 offset = hand - centre;
                float along = Vector3.Dot(offset, axis);
                Vector3 radial = offset - axis * along;
                float radius = Mathf.Max(bounds.extents.x, bounds.extents.y);
                float distance = radial.magnitude;
                if (Mathf.Abs(along) <= bounds.extents.z + BrushMargin && distance <= radius + BrushMargin && distance > 0.01f)
                {
                    // The hand's motion around the axis, as the drum's surface speed.
                    Vector3 tangent = Vector3.Cross(axis, radial / distance);
                    float surface = Vector3.Dot(_handVelocity, tangent);
                    if (Mathf.Abs(surface) >= BrushMinSpeed)
                    {
                        float target = surface / Mathf.Max(0.03f, distance) * Mathf.Rad2Deg;
                        if (Mathf.Abs(target) > Mathf.Abs(fitted.DrumSpeed) || Mathf.Sign(target) != Mathf.Sign(fitted.DrumSpeed))
                            fitted.DrumSpeed = target;
                    }
                }
            }

            if (!float.IsNaN(fitted.DrumTarget))
            {
                // Advancing a chamber after a shot: a quick, eased turn.
                fitted.DrumAngle = Mathf.MoveTowards(fitted.DrumAngle, fitted.DrumTarget, 720f * dt);
                if (Mathf.Approximately(fitted.DrumAngle, fitted.DrumTarget))
                    fitted.DrumTarget = float.NaN;
            }
            else if (Mathf.Abs(fitted.DrumSpeed) > DrumSettleSpeed)
            {
                fitted.DrumAngle += fitted.DrumSpeed * dt;
                fitted.DrumSpeed *= Mathf.Exp(-DrumFriction * dt);
            }
            else
            {
                // Settling into the nearest chamber.
                fitted.DrumSpeed = 0f;
                float slot = Mathf.Round(fitted.DrumAngle / DrumStep) * DrumStep;
                fitted.DrumAngle = Mathf.MoveTowards(fitted.DrumAngle, slot, 180f * dt);
            }

            fitted.DrumAngle = Mathf.Repeat(fitted.DrumAngle + 180f, 360f * 64f) - 180f;
            if (!float.IsNaN(fitted.DrumTarget) && Mathf.Abs(fitted.DrumTarget - fitted.DrumAngle) > 360f)
                fitted.DrumTarget = float.NaN;

            // A tick in the hand as each chamber passes.
            int chamber = Mathf.FloorToInt(fitted.DrumAngle / DrumStep + 0.5f);
            if (chamber != fitted.DrumSlot)
            {
                fitted.DrumSlot = chamber;
                OpenXr.OpenXrControllers.Pulse(offHand, 0.008f, 0.2f);
                DrumClick(fitted);
            }

            drum.localRotation = fitted.Model.SocketRotation * Quaternion.AngleAxis(fitted.DrumAngle, Vector3.forward);
        }

        // A magazine pulled in with the gravity glove that reaches the gun's empty well (or
        // runs into the gun) goes straight in.
        static void InstallFlying(Fitted fitted)
        {
            Loose l = _homing;
            if (l == null || l.Object == null || !l.Flying || fitted.Seated || fitted.Clip == null || l.Model.Name != fitted.Model.Name)
                return;
            Vector3 socket = fitted.Root.TransformPoint(fitted.Model.SocketPosition);
            Vector3 centre = Centre(l);
            bool near = (centre - socket).magnitude <= FlyInstallDistance;
            if (!near && _shapesWork && EnsureShapes(fitted.Model, l.Model))
            {
                Transform t = l.Object.transform;
                _bodyShape.transform.localScale = fitted.Root.lossyScale;
                near = Physics.ComputePenetration(_magShape, t.position, t.rotation, _bodyShape, fitted.Root.position, fitted.Root.rotation, out _, out _);
            }

            if (!near)
                return;
            _loose.Remove(l);
            Forget(l);
            UnityEngine.Object.Destroy(l.Object);
            fitted.Seated = true;
            fitted.Clip.SetActive(true);
            fitted.Clip.transform.localPosition = fitted.Model.SocketPosition;
            MagazineClick(fitted, true);
            int gunHand = Plugin.SwapHands.Value ? 0 : 1;
            OpenXr.OpenXrControllers.Pulse(gunHand, 0.05f, 0.7f);
            Load(fitted, l.Rounds);
            Plugin.Log.LogInfo("Gravity glove: the magazine flew straight into " + fitted.Root.name + ".");
        }

        // ---- Gravity glove -------------------------------------------------------------

        static Vector3 Centre(Loose l)
        {
            return l.Object.transform.TransformPoint(l.Model.Clip.bounds.center);
        }

        // The hand's velocity in the world, with the player's own movement taken out: last
        // frame's tracked position is mapped with this frame's mapping.
        static void TrackHandVelocity(OpenXr.ControllerHand off, bool tracked, Vector3 hand)
        {
            float dt = Time.unscaledDeltaTime;
            if (tracked && _lastRawValid && dt > 1e-4f
                && HeadPosePatch.TryMapTracked(_lastRaw, Quaternion.identity, out Vector3 last, out _))
            {
                Vector3 velocity = (hand - last) / dt;
                _handVelocity = Vector3.Lerp(_handVelocity, velocity, 0.5f);
            }
            else
            {
                _handVelocity = Vector3.zero;
            }

            _lastRawValid = tracked;
            if (tracked)
                _lastRaw = off.GripPosition;
        }

        // The magazine closest to where the hand points (as a gun in that hand would), within
        // a narrow cone and in sight.
        static Loose Aimed(Vector3 hand, Quaternion handRotation)
        {
            Vector3 direction = handRotation * Quaternion.Euler(Plugin.GunPitch.Value, 0f, 0f) * Vector3.forward;
            // Every candidate is scored first; line of sight (a raycast) is checked only from the
            // best down, until one is in sight, rather than for every magazine every frame.
            _candidates.Clear();
            for (int i = 0; i < _loose.Count; i++)
            {
                Loose l = _loose[i];
                if (l.Object == null || l.Rounds == Fresh || l == _homing)
                    continue;
                Vector3 to = Centre(l) - hand;
                float distance = to.magnitude;
                if (distance > GravityRange)
                    continue;
                // Beneath the hand (on the floor at your feet): picked out without pointing,
                // since pointing straight down is hard to do.
                Vector3 flat = new Vector3(to.x, 0f, to.z);
                if (distance > CloseReach && to.y < 0f && -to.y <= BeneathDepth && flat.magnitude <= BeneathRadius)
                {
                    _candidates.Add(new Candidate { Loose = l, Score = flat.magnitude / BeneathRadius - 1.5f, NeedsSight = true });
                    continue;
                }

                if (distance <= CloseReach)
                {
                    // Close by: the nearest one, wherever the hand points.
                    _candidates.Add(new Candidate { Loose = l, Score = distance / CloseReach - 1f, NeedsSight = false });
                    continue;
                }

                // Within the cone, or close enough to the pointing line however far away it is.
                float angle = Vector3.Angle(direction, to);
                float along = Vector3.Dot(to, direction);
                float off = along > 0f ? (to - direction * along).magnitude : float.MaxValue;
                if (angle > GravityAngle && off > GravityRadius)
                    continue;
                _candidates.Add(new Candidate { Loose = l, Score = angle, NeedsSight = true });
            }

            if (_candidates.Count == 0)
                return null;
            _candidates.Sort((a, b) => a.Score.CompareTo(b.Score));
            for (int i = 0; i < _candidates.Count; i++)
            {
                Candidate c = _candidates[i];
                if (!c.NeedsSight || !Blocked(hand, Centre(c.Loose)))
                    return c.Loose;
            }

            return null;
        }

        struct Candidate
        {
            public Loose Loose;
            public float Score;
            public bool NeedsSight;
        }

        static readonly List<Candidate> _candidates = new List<Candidate>();

        // The player's capsule and any other collider on the player (hit boxes and the like):
        // they neither hide magazines from the hand nor catch falling ones.
        static bool IsPlayer(Collider c)
        {
            if (c.TryCast<CharacterController>() != null)
                return true;
            Transform body = ControllerPose.PlayerBody;
            return body != null && c.transform.IsChildOf(body);
        }

        static bool Blocked(Vector3 from, Vector3 to)
        {
            Vector3 d = to - from;
            float distance = d.magnitude;
            if (distance <= 0.01f)
                return false;
            var hits = Physics.RaycastAll(from, d / distance, distance, ~0, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < hits.Length; i++)
            {
                // The surface the magazine lies on is hit near it when pointing down at a
                // shallow angle; only something well short of it is in the way.
                Collider c = hits[i].collider;
                if (c != null && !IsPlayer(c) && (hits[i].point - to).magnitude > BlockClearance)
                    return true;
            }

            return false;
        }

        // The off hand on or by the gun is steadying it, not pointing at magazines.
        // The gun's renderers, looked up again when the weapon changes or once a second (the
        // mod's own parts come and go), not every frame.
        static IntPtr _nearGunWeapon;
        static float _nearGunRefreshAt;
        static Renderer[] _nearGunRenderers = Array.Empty<Renderer>();

        static bool NearGun(object weapon, Vector3 hand)
        {
            if (!(weapon is Component gun) || gun == null)
                return false;
            if (gun.Pointer != _nearGunWeapon || Time.unscaledTime >= _nearGunRefreshAt)
            {
                _nearGunWeapon = gun.Pointer;
                _nearGunRefreshAt = Time.unscaledTime + 1f;
                _nearGunRenderers = gun.GetComponentsInChildren<Renderer>(false);
            }

            // Measured against each mesh's own box in its own space, to its surface. A world-
            // space box around a long gun held at an angle (the grenade launcher's) reached far
            // past the gun, so the hand had to be held well away before it could point at a
            // magazine. Effects (particles, flashes) do not count.
            Renderer[] renderers = _nearGunRenderers;
            for (int i = 0; i < renderers.Length; i++)
            {
                Renderer r = renderers[i];
                if (r == null || (!r.enabled && !r.gameObject.name.StartsWith("DereliktVR.", StringComparison.Ordinal)))
                    continue;
                if (r.TryCast<MeshRenderer>() == null && r.TryCast<SkinnedMeshRenderer>() == null)
                    continue;
                Transform t = r.transform;
                Bounds local = r.localBounds;
                Vector3 closest = local.ClosestPoint(t.InverseTransformPoint(hand));
                if ((t.TransformPoint(closest) - hand).magnitude <= NearGunMargin)
                    return true;
            }

            return false;
        }

        static void SetTarget(Loose target, int offHand)
        {
            if (target == _target)
                return;
            if (_target != null && _target.Object != null && _target != _locked)
                _target.Object.transform.localScale = ScaleFor(_target.Model);
            _target = target;
            if (target != null)
                OpenXr.OpenXrControllers.Pulse(offHand, 0.01f, 0.15f);
        }

        // A pointed-at magazine swells gently so you can see which one you have.
        static void Pulse(Loose l)
        {
            if (l.Object != null)
                l.Object.transform.localScale = ScaleFor(l.Model) * (1f + 0.15f * Mathf.Abs(Mathf.Sin(Time.unscaledTime * 7f)));
        }

        // Marks the magazine pointed at (or gripped from afar) with the game's interact crosshair.
        static void UpdateMarker()
        {
            Loose marked = _locked ?? _target;
            bool show = marked != null && marked.Object != null && _held == null && _pulling == null;
            float size = _locked != null ? 0.85f + 0.1f * Mathf.Sin(Time.unscaledTime * 14f) : 1f;
            VrHud.SetGravityMarker(show, show ? Centre(marked) : Vector3.zero, size);
        }

        // Throws the magazine the way the Alyx gravity gloves do: a lob that rises well above
        // the hand (higher the further it comes from), timed to drop into the hand, tumbling
        // as it flies and steered to wherever the hand has moved over the last part.
        static void Launch(Loose l, Vector3 hand, int offHand, float flick, Vector3 handVelocity)
        {
            Transform t = l.Object.transform;
            t.localScale = ScaleFor(l.Model);
            Vector3 from = Centre(l);
            Vector3 to = hand;
            float g = Mathf.Max(0.1f, -Physics.gravity.y);
            float distance = (to - from).magnitude;

            // The flick sets the throw: a gentle one floats it up high and slow, a hard one
            // brings it in faster and flatter.
            float strength = Mathf.Clamp(flick / FlickSpeed, 1f, 3f);
            float height = Mathf.Clamp(0.25f + 0.3f * distance, 0.35f, 1.4f) / Mathf.Sqrt(strength);
            float apex = Mathf.Max(from.y, to.y) + height;
            float up = Mathf.Sqrt(2f * g * (apex - from.y));
            float rise = up / g;
            float fall = Mathf.Sqrt(2f * (apex - to.y) / g);
            float seconds = rise + fall;
            Vector3 across = to - from;
            across.y = 0f;
            l.Velocity = across / seconds + Vector3.up * up;

            // And its direction carries over: a flick off to one side swings the magazine out
            // that way first, and the homing curves it back into the hand.
            Vector3 line = (to - from) / Mathf.Max(0.01f, distance);
            Vector3 sideways = handVelocity - line * Vector3.Dot(handVelocity, line);
            sideways.y = 0f;
            l.Velocity += Vector3.ClampMagnitude(sideways * FlickCarry, 3f);

            l.Resting = false;
            l.Flying = true;
            l.LaunchedAt = Time.time;
            l.FlightTime = seconds;
            l.Spin = UnityEngine.Random.onUnitSphere * TumbleSpeed * Mathf.Sqrt(strength);
            l.Since = Time.time;
            _homing = l;
            _locked = null;
            _target = null;
            OpenXr.OpenXrControllers.Pulse(offHand, 0.05f, 0.7f);
        }

        // One step of a gravity-glove flight. Returns false once the flight is over (missed),
        // so the magazine falls and lands as any other.
        static bool Fly(Loose l, float dt)
        {
            float elapsed = Time.time - l.LaunchedAt;
            if (elapsed > l.FlightTime + 0.25f)
            {
                l.Flying = false;
                return false;
            }

            Transform t = l.Object.transform;
            float remaining = l.FlightTime - elapsed;
            float progress = elapsed / Mathf.Max(0.05f, l.FlightTime);
            if (progress >= SteerStart && remaining > 0.04f)
            {
                // It follows the hand all the way in, more firmly as it nears.
                Vector3 centre = Centre(l);
                Vector3 wanted = (_handNow - centre) / remaining - 0.5f * Physics.gravity * remaining;
                float gain = Mathf.Lerp(1.5f, 14f, progress);
                l.Velocity = Vector3.Lerp(l.Velocity, wanted, 1f - Mathf.Exp(-gain * dt));
            }

            l.Velocity += Physics.gravity * dt;
            t.position += l.Velocity * dt;
            t.Rotate(l.Spin * dt, Space.World);
            return true;
        }

        // ---- Magazine sounds -----------------------------------------------------------

        // Clicks cut from the game's own reload sounds: the magazine leaving and going in.
        sealed class MagazineSound
        {
            public string Clip;
            public float OutStart, OutLength, InStart, InLength;
        }

        static readonly Dictionary<string, MagazineSound> _sounds = new Dictionary<string, MagazineSound>(StringComparer.OrdinalIgnoreCase)
        {
            ["Weapon_Assault_Rifle"] = new MagazineSound { Clip = "276958__gfl7__ak47-reload-sound", OutStart = 0.04f, OutLength = 0.18f, InStart = 0.5f, InLength = 0.26f },
            ["Weapon_Pistol"] = new MagazineSound { Clip = "Pistol_Reload", OutStart = 0.08f, OutLength = 0.15f, InStart = 0.38f, InLength = 0.26f },
        };

        static readonly HashSet<string> _missingSounds = new HashSet<string>();
        static readonly Dictionary<string, AudioClip> _clips = new Dictionary<string, AudioClip>(StringComparer.OrdinalIgnoreCase);

        internal static AudioClip FindClip(string name)
        {
            if (_clips.TryGetValue(name, out AudioClip clip) && clip != null)
                return clip;
            var all = Resources.FindObjectsOfTypeAll<AudioClip>();
            for (int i = 0; i < all.Length; i++)
            {
                if (all[i] != null && all[i].name == name)
                {
                    _clips[name] = all[i];
                    return all[i];
                }
            }

            return null;
        }

        // The gun's sound source for magazine sounds, mixed like the gun's own sounds.
        static AudioSource EnsureAudio(Fitted fitted)
        {
            if (fitted.Audio != null)
                return fitted.Audio;
            var go = new GameObject("DereliktVR.MagazineSound");
            go.transform.SetParent(fitted.Root, false);
            fitted.Audio = go.AddComponent<AudioSource>();
            fitted.Audio.playOnAwake = false;
            AudioSource own = fitted.Root.GetComponentInChildren<AudioSource>(true);
            if (own != null && own != fitted.Audio)
            {
                fitted.Audio.outputAudioMixerGroup = own.outputAudioMixerGroup;
                fitted.Audio.spatialBlend = own.spatialBlend;
                fitted.Audio.volume = own.volume;
                fitted.Audio.rolloffMode = own.rolloffMode;
                fitted.Audio.minDistance = own.minDistance;
                fitted.Audio.maxDistance = own.maxDistance;
            }

            return fitted.Audio;
        }

        // A revolver-style click as a drum chamber passes: the game's metal click, or the gun's
        // dry-fire click where that is not loaded. Clicks overlap, so a fast spin rattles.
        const string DrumClickClip = "475195__sheyvan__metal-click";
        static AudioClip _drumClick;
        static bool _drumClickSearched;

        static void DrumClick(Fitted fitted)
        {
            try
            {
                if (_drumClick == null && !_drumClickSearched)
                {
                    _drumClickSearched = true;
                    _drumClick = FindClip(DrumClickClip);
                }

                AudioClip clip = _drumClick;
                if (clip == null)
                {
                    var gun = new Weapons.Weapon(fitted.Weapon).TryCast<Weapons.RangeWeapon>();
                    clip = gun != null ? gun.noAmmoSound : null;
                }

                if (clip == null)
                    return;
                AudioSource audio = EnsureAudio(fitted);
                if (fitted.Clip != null)
                    audio.transform.position = fitted.Clip.transform.position;
                audio.pitch = UnityEngine.Random.Range(0.94f, 1.08f);
                audio.PlayOneShot(clip, 0.6f);
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning("Drum click failed: " + ex.Message);
            }
        }

        static void MagazineClick(Fitted fitted, bool goingIn)
        {
            try
            {
                if (fitted == null || fitted.Root == null)
                    return;
                if (!_sounds.TryGetValue(fitted.Model.Name, out MagazineSound sound))
                    sound = new MagazineSound { Clip = "" };
                AudioClip clip = sound.Clip.Length > 0 ? FindClip(sound.Clip) : null;
                float start = goingIn ? sound.InStart : sound.OutStart;
                float length = goingIn ? sound.InLength : sound.OutLength;
                if (clip == null)
                {
                    // Not loaded in this level: the start and end of the gun's own reload sound.
                    var gun = new Weapons.Weapon(fitted.Weapon).TryCast<Weapons.RangeWeapon>();
                    clip = gun != null ? gun.reloadSound : null;
                    if (clip == null)
                        return;
                    length = 0.25f;
                    start = goingIn ? Mathf.Max(0f, clip.length - length) : 0f;
                    if (_missingSounds.Add(sound.Clip + "|" + fitted.Model.Name))
                        Plugin.Log.LogInfo("Magazine sound for " + fitted.Model.Name + ": " + (sound.Clip.Length > 0 ? sound.Clip + " is not loaded; " : "") + "using the ends of " + clip.name + ".");
                }
                EnsureAudio(fitted);

                if (fitted.Clip != null)
                    fitted.Audio.transform.position = fitted.Clip.transform.position;
                if (start >= clip.length)
                    return;
                fitted.Audio.Stop();
                fitted.Audio.pitch = 1f;
                fitted.Audio.clip = clip;
                fitted.Audio.time = start;
                fitted.Audio.Play();
                fitted.Audio.SetScheduledEndTime(AudioSettings.dspTime + length);
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning("Magazine sound failed: " + ex.Message);
            }
        }

        // ---- Loose magazines ------------------------------------------------------------

        static Loose Drop(GameObject go, Model model, int rounds, Weapons.WeaponType type, Vector3 velocity)
        {
            var dropped = new Loose { Object = go, Model = model, Rounds = rounds, Type = type, Velocity = velocity, Since = Time.time };
            _loose.Add(dropped);

            return dropped;
        }

        // Distance from a hand to a magazine's box (0 inside it), so a long magazine can be
        // taken anywhere along it rather than only near its middle.
        static float ToMagazine(Transform magazine, Mesh mesh, Vector3 hand)
        {
            Vector3 local = magazine.InverseTransformPoint(hand);
            Vector3 closest = mesh.bounds.ClosestPoint(local);
            return (magazine.TransformPoint(closest) - hand).magnitude;
        }

        static void Forget(Loose l)
        {
            if (_target == l)
                _target = null;
            if (_locked == l)
                _locked = null;
            if (_homing == l)
                _homing = null;
        }

        static Loose NearestLoose(Vector3 hand)
        {
            Loose best = null;
            float bestDistance = LooseGrabDistance;
            for (int i = 0; i < _loose.Count; i++)
            {
                Loose l = _loose[i];
                if (l.Object == null || l.Rounds == Fresh)
                    continue;
                float distance = ToMagazine(l.Object.transform, l.Model.Clip, hand) - l.Model.GrabMargin;
                if (distance <= bestDistance)
                {
                    bestDistance = distance;
                    best = l;
                }
            }

            return best;
        }

        // Magazines fall until they hit something and then stay where they land. A fresh one
        // (never loaded) just disappears after landing.
        static void UpdateLoose()
        {
            float dt = Time.deltaTime;
            for (int i = _loose.Count - 1; i >= 0; i--)
            {
                Loose l = _loose[i];
                if (l.Object == null)
                {
                    // Gone with its level: its rounds are lost with it.
                    _loose.RemoveAt(i);
                    Forget(l);
                    continue;
                }

                if (l.Resting)
                {
                    if ((l.Rounds == Fresh && Time.time - l.Since > FreshLinger) || (l.Rounds == 0 && Time.time - l.Since > EmptyLinger))
                    {
                        UnityEngine.Object.Destroy(l.Object);
                        _loose.RemoveAt(i);
                        Forget(l);
                    }

                    continue;
                }

                if (Time.time - l.Since > FallLimit)
                {
                    // Fell out of the world: lost.
                    UnityEngine.Object.Destroy(l.Object);
                    _loose.RemoveAt(i);
                    Forget(l);
                    continue;
                }

                if (l.Flying && Fly(l, dt))
                    continue;

                l.Velocity += Physics.gravity * dt;
                Transform t = l.Object.transform;
                Vector3 step = l.Velocity * dt;
                if (Ground(t.position, step, out RaycastHit hit))
                {
                    if (hit.normal.y >= MinGroundUp)
                    {
                        Land(l, hit);
                    }
                    else
                    {
                        // A wall or ceiling: off it, losing most of the speed.
                        l.Velocity = Vector3.Reflect(l.Velocity, hit.normal) * Bounce;
                        t.position = hit.point + hit.normal * 0.03f;
                        l.Spin *= 0.5f;
                    }
                }
                else
                {
                    t.position += step;
                    t.Rotate(l.Spin * dt, Space.World);
                }
            }
        }

        internal static bool Ground(Vector3 from, Vector3 step, out RaycastHit ground)
        {
            ground = default;
            float distance = step.magnitude + 0.02f;
            if (distance < 1e-4f)
                return false;
            var hits = Physics.RaycastAll(from, step.normalized, distance, ~0, QueryTriggerInteraction.Ignore);
            float best = float.MaxValue;
            bool found = false;
            for (int i = 0; i < hits.Length; i++)
            {
                RaycastHit hit = hits[i];
                // Not the player's own body.
                if (hit.collider == null || IsPlayer(hit.collider) || hit.distance >= best)
                    continue;
                best = hit.distance;
                ground = hit;
                found = true;
            }

            return found;
        }

        // Lies the magazine on its side on the surface it hit.
        static void Land(Loose l, RaycastHit hit)
        {
            Transform t = l.Object.transform;
            Vector3 normal = hit.normal;
            Vector3 forward = Vector3.ProjectOnPlane(t.forward, normal);
            if (forward.sqrMagnitude < 1e-4f)
                forward = Vector3.ProjectOnPlane(t.up, normal);
            Quaternion rotation = Quaternion.LookRotation(forward, normal) * Quaternion.Euler(0f, 0f, 90f);
            Bounds bounds = l.Model.Clip.bounds;
            if (l.Model.Shell)
            {
                // A shell lies on its side, along its length.
                Vector3 along = Vector3.ProjectOnPlane(t.right, normal);
                if (along.sqrMagnitude < 1e-4f)
                    along = forward;
                rotation = Quaternion.LookRotation(along.normalized, normal) * Quaternion.FromToRotation(Vector3.right, Vector3.forward);
                float scale = t.localScale.x;
                t.SetPositionAndRotation(hit.point + normal * Mathf.Max(bounds.extents.y, bounds.extents.z) * scale - rotation * (bounds.center * scale), rotation);
            }
            else
            {
                t.SetPositionAndRotation(hit.point + normal * bounds.extents.x - rotation * bounds.center, rotation);
            }
            l.Resting = true;
            if (_homing == l)
                _homing = null;
            l.Since = Time.time;
        }

        // The game's reload runs a sequence (animation, then the ammo top-up); after seating a
        // magazine it is finished at once.
        static void CompleteReload()
        {
            if (Time.unscaledTime > _completeReloadUntil)
                return;
            object weapons = ControllerPose.WeaponsController;
            if (weapons == null)
                return;
            if (_reloadSequenceField == null)
                _reloadSequenceField = Il2.Field(weapons.GetType(), "_reloadingSequence");
            if (_reloadSequenceField?.GetValue(weapons) is DG.Tweening.Tween sequence && DG.Tweening.TweenExtensions.IsActive(sequence))
            {
                DG.Tweening.TweenExtensions.Complete(sequence, true);
                _completeReloadUntil = 0f;
            }
        }

        // A shot turns a revolving drum on to its next chamber.
        // A shot (the loaded rounds going down while the drum is in) stops any spin and turns the
        // drum on a chamber per round. (TryToFire's result, the recoil, is 0 for the grenade
        // launcher, so shots are seen by the rounds instead.)
        static void DrumShots(Fitted fitted)
        {
            if (!fitted.Seated)
            {
                fitted.LastRounds = -1;
                return;
            }

            var gun = new Weapons.Weapon(fitted.Weapon).TryCast<Weapons.RangeWeapon>();
            if (gun == null)
                return;
            int rounds = gun.CurrentAmmo;
            if (fitted.LastRounds > rounds)
            {
                fitted.DrumSpeed = 0f;
                float from = float.IsNaN(fitted.DrumTarget) ? Mathf.Round(fitted.DrumAngle / DrumStep) * DrumStep : fitted.DrumTarget;
                fitted.DrumTarget = from + DrumStep * Mathf.Min(DrumSlots, fitted.LastRounds - rounds);
            }

            fitted.LastRounds = rounds;
        }

        // No magazine, no shot: a dry click instead.
        static bool FirePrefix(object __instance, ref float __result)
        {
            try
            {
                if (!(__instance is Component gun) || !_fitted.TryGetValue(gun.Pointer, out Fitted fitted) || fitted.Seated || fitted.Clip == null)
                    return true;
                __result = 0f;
                if (Time.unscaledTime >= _dryClickAt)
                {
                    _dryClickAt = Time.unscaledTime + 0.35f;
                    AccessTools.Method(__instance.GetType(), "PlayNoAmmoSound")?.Invoke(__instance, null);
                    ShotLog.Blocked("no magazine in " + fitted.Root.name);
                }

                return false;
            }
            catch
            {
                return true;
            }
        }
    }
}
