using BepInEx;
using Jotunn.Configs;
using Jotunn.Entities;
using Jotunn.Managers;
using UnityEngine;
using Jotunn.Utils;
using HarmonyLib;


namespace JotunnModStub
{
    

    [BepInPlugin(PluginGUID, PluginName, PluginVersion)]
    [BepInDependency(Jotunn.Main.ModGuid)]
    [NetworkCompatibility(CompatibilityLevel.EveryoneMustHaveMod, VersionStrictness.Minor)]
    
    internal class JotunnModStub : BaseUnityPlugin
    {
        public const string PluginGUID = "com.Jurdus.Skis";
        public const string PluginName = "Skis";
        public const string PluginVersion = "0.0.1";

        // Use this class to add your own localization to the game
        // https://valheim-modding.github.io/Jotunn/tutorials/localization.html
        public static CustomLocalization Localization = LocalizationManager.Instance.GetLocalization();
        private AssetBundle bundle;
        private void Awake()
        {
            // Jotunn comes with its own Logger class to provide a consistent Log style for all mods using it
            Jotunn.Logger.LogInfo("Skis has landed");
            bundle = AssetUtils.LoadAssetBundleFromResources("skis", GetType().Assembly);
            PrefabManager.OnVanillaPrefabsAvailable += AddSkis;

            new Harmony(PluginGUID).PatchAll();

            // To learn more about Jotunn's features, go to
            // https://valheim-modding.github.io/Jotunn/tutorials/overview.html
        }
    
    private void AddSkis()
        {
            var config = new ItemConfig
            {
                Name = "Skis",
                Description = "A pair of skis.",
                CraftingStation = "piece_workbench",
                Requirements = new[]
                {
                    new RequirementConfig("FineWood", 10),
                    new RequirementConfig("WolfPelt", 2)
                }
            };
            var skis = new CustomItem("Skis", "BeltStrength", config);
            var prefab = skis.ItemPrefab;

            // hide the belt visuals
            foreach (var r in prefab.GetComponentsInChildren<Renderer>(true))
                r.enabled = false;

            var model = bundle.LoadAsset<GameObject>("SkiModel");

            // what you see when it's dropped on the ground
            Instantiate(model, prefab.transform).name = "ground_model";

            // what you see on the player
            AddToBone(prefab, model, "LeftFoot", new Vector3(0, 0, 0), new Vector3(0, -0.12f, 0));
            AddToBone(prefab, model, "RightFoot", new Vector3(0, 0, 0), new Vector3(0.1f, -0.12f, 0));
            // remove Megingjord's carry weight bonus
            skis.ItemDrop.m_itemData.m_shared.m_equipStatusEffect = null;

            var icon = RenderManager.Instance.Render(new RenderManager.RenderRequest(model)
            {
                Rotation = RenderManager.IsometricRotation
            });
            if (icon != null)
                skis.ItemDrop.m_itemData.m_shared.m_icons = new[] { icon };

            ItemManager.Instance.AddItem(skis);
            PrefabManager.OnVanillaPrefabsAvailable -= AddSkis;
        }

        private void AddToBone(GameObject prefab, GameObject model, string bone, Vector3 rotation, Vector3 position)
        {
            var holder = new GameObject("attach_" + bone);
            holder.transform.SetParent(prefab.transform, false);
            holder.SetActive(false);
            Instantiate(model, holder.transform);
            holder.AddComponent<SkiTilt>().Rotation = rotation;
            holder.AddComponent<SkiTilt>().Position = position;
        }
    }
    public class SkiTilt : MonoBehaviour
    {
        public Vector3 Rotation; // set per foot in AddSkis

        public Vector3 Position;

        private void Start()
        {
            Invoke(nameof(Report), 1f);
        }

        private void Report()
        {
            var renderers = GetComponentsInChildren<Renderer>(true);
            Jotunn.Logger.LogInfo($"{name}: renderers found = {renderers.Length}");

            foreach (var r in renderers)
                Jotunn.Logger.LogInfo($"{name}: {r.name} " +
                    $"visible={r.enabled && r.gameObject.activeInHierarchy} " +
                    $"size={r.bounds.size.ToString("F3")} " +
                    $"offset={(r.bounds.center - transform.position).ToString("F3")}");
        }
        private void LateUpdate()
        {
            var character = GetComponentInParent<Character>();
            if (character == null) return;

            Vector3 up = Vector3.up;
            int mask = LayerMask.GetMask("Default", "static_solid",
                                         "Default_small", "piece", "terrain");
            if (Physics.Raycast(transform.position + Vector3.up, Vector3.down,
                                out RaycastHit hit, 2f, mask))
                up = hit.normal;

            Vector3 forward = Vector3.ProjectOnPlane(character.transform.forward, up);
            Quaternion slope = Quaternion.LookRotation(forward, up);

            Transform ski = transform.GetChild(0);
            ski.rotation = slope * Quaternion.Euler(Rotation);
            ski.position = transform.position + slope * Position;
        }
    }

    // stops movement while the skis are on
    [HarmonyPatch(typeof(Player), nameof(Player.SetControls))]
    public static class SkiControls
    {
        public static float Turn; // -1 = A, 1 = D
        public static float Push; // 1 = W
        public static bool Brake; // Space

        private static void Prefix(Player __instance, ref Vector3 movedir,
            ref bool jump, ref bool crouch, ref bool run, ref bool autoRun,
            ref bool dodge, ref bool ___m_autoRun)
        {
            if (__instance != Player.m_localPlayer) return;
            if (__instance.GetComponentInChildren<SkiTilt>() == null) return;

            Turn = movedir.x;
            Push = movedir.z;
            Brake = ZInput.GetButton("Jump");
            movedir = Vector3.zero;
            jump = crouch = run = autoRun = dodge = false;
            ___m_autoRun = false;
        }
    }

    // replaces walking with ski physics
    [HarmonyPatch(typeof(Character), "UpdateWalking")]
    public static class SkiPhysics
    {
        // ADJUST THESE
        private const float BrakeStrength = 10f; // speed lost per second
        private const float SpeedConstant = 8f;  
        private const float Friction = 1f;       // speed lost per second
        private const float MaxSpeed = 20f;
        private const float TurnSpeed = 90f;     // degrees per second
        
        private const float PushForce = 4f;      // strength of W
        private const float PushMaxSpeed = 4f;   // W does nothing above this
        private static float speed;
        private static bool wasBlocked;
        private static Vector3 wanted; // velocity we asked for last tick

        private static bool Prefix(Character __instance, float dt, Rigidbody ___m_body,
                           ref float ___m_maxAirAltitude, ZSyncAnimation ___m_zanim)
        {
            if (__instance != Player.m_localPlayer) return true;

            if (__instance.GetComponentInChildren<SkiTilt>() == null)
            {
                speed = 0f;
                wanted = Vector3.zero;
                return true; // normal walking
            }
            ___m_maxAirAltitude = __instance.transform.position.y;
            ___m_zanim.SetFloat("forward_speed", 0f);
            ___m_zanim.SetFloat("sideway_speed", 0f);
            ___m_zanim.SetFloat("turn_speed", 0f);
            // turn with A and D
            Quaternion turned = __instance.transform.rotation *
                                Quaternion.Euler(0, SkiControls.Turn * TurnSpeed * dt, 0);
            __instance.transform.rotation = turned;
            ___m_body.rotation = turned;

            // did something stop us since the last tick?
            Vector3 v = ___m_body.linearVelocity;
            Vector3 flatWanted = new Vector3(wanted.x, 0, wanted.z);
            if (flatWanted.magnitude > 1f)
            {
                Vector3 flatActual = new Vector3(v.x, 0, v.z);
                float ratio = Vector3.Dot(flatActual, flatWanted) / flatWanted.sqrMagnitude;
                if (ratio < 0.7f)
                {
                    speed *= Mathf.Clamp01(ratio);
                    wanted *= Mathf.Clamp01(ratio);
                }
            }

            // in the air: keep momentum and let gravity work

            if (!__instance.IsOnGround()) return false;

            int mask = LayerMask.GetMask("Default", "static_solid",
                                         "Default_small", "piece", "terrain");
            Vector3 normal = Vector3.up;
            if (Physics.Raycast(__instance.transform.position + Vector3.up, Vector3.down,
                                out RaycastHit hit, 2f, mask))
                normal = hit.normal;

            Vector3 forward = Vector3.ProjectOnPlane(__instance.transform.forward, normal).normalized;
            Vector3 downhill = Vector3.ProjectOnPlane(Vector3.down, normal).normalized;

            float facing = Vector3.Dot(forward, downhill);  // -1 uphill, 1 downhill
            float steepness = Mathf.Clamp01(Vector3.Angle(Vector3.up, normal) / 60f);

            speed += facing * steepness * SpeedConstant * dt;
            Player player = (Player)__instance;

            if (SkiControls.Push > 0f && speed < PushMaxSpeed && player.HaveStamina())
            {
                speed = Mathf.MoveTowards(speed, PushMaxSpeed, PushForce * dt);

                // same base cost as sprinting, cheaper as your Run skill goes up
                float drain = player.m_runStaminaDrain *
                    Mathf.Lerp(1f, 0.5f, player.GetSkillFactor(Skills.SkillType.Run));
                player.UseStamina(drain * dt * Game.m_moveStaminaRate);
            }
                speed = Mathf.MoveTowards(speed, PushMaxSpeed, PushForce * dt);
            speed = Mathf.MoveTowards(speed, 0f, Friction * dt);
            if (SkiControls.Brake)
                speed = Mathf.MoveTowards(speed, 0f, BrakeStrength * dt);
            speed = Mathf.Clamp(speed, -MaxSpeed, MaxSpeed);
            // look ahead for something solid at waist height
            Vector3 direction = forward * Mathf.Sign(speed);
            direction.y = 0f;
            direction.Normalize();

            bool blocked = Physics.SphereCast(
                    __instance.transform.position + Vector3.up, 0.3f, direction,
                    out RaycastHit wall, 0.4f + Mathf.Abs(speed) * dt, mask)
                && wall.normal.y < 0.5f; // ignore ground and gentle slopes

            if (blocked)
            {
                // 1 = straight into it, 0 = just brushing past
                float headOn = Mathf.Clamp01(-Vector3.Dot(direction, wall.normal));
                if (!wasBlocked) speed *= 1f - headOn;
                else if (headOn > 0.7f) speed = 0f;
            }
            wasBlocked = blocked;
            // the small push into the ground stops you bouncing off bumps
            ___m_body.linearVelocity = forward * speed - normal;
            return false;
        }
    }
}