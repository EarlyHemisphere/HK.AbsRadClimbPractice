using GlobalEnums;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
using Modding;
using SFCore.Utils;
using System.Collections;
using System.Linq;
using System.Reflection;
using UnityEngine;

namespace AbsRadClimbPractice {
    public class ClimbPracticeBehaviour: MonoBehaviour {
        private GameObject knight;
        private GameObject absRad;
        private HealthManager absRadHealth;
        private PlayMakerFSM controlFSM;
        private PlayMakerFSM attackChoicesFSM;
        private PlayMakerFSM attackCommandsFSM;
        private PlayMakerFSM phaseControlFSM;
        private PlayMakerFSM teleportFSM;
        private Rigidbody2D absRadBody;
        private Vector3 stationaryPosition;
        private RigidbodyType2D originalBodyType;
        private RigidbodyConstraints2D originalConstraints;
        private bool absRadStationary;
        private bool firstClimbStarted = false;
        private bool climbReset = false;
        private bool resetClimbInProgress = false;
        private bool hazardDamage = false;
        private bool lethalHazardDamage = false;
        private bool overrideHazardRespawn = false; // forces the next hazard respawn to use the practice spawn instead of the arena's checkpoint
        private bool refreshHealthHud = false; // set when a hazard-triggered reset needs the mask HUD redrawn after respawn
        private float manualResetPendingUntil = 0f; // short grace window after a keybind reset during which hazard damage is still treated as reset-worthy

        // HeroController.SetState(ActorStates) is private; needed to force the hero out of a "knockback storage" stuck state
        private static readonly MethodInfo heroSetStateMethod = typeof(HeroController).GetMethod(
            "SetState", BindingFlags.NonPublic | BindingFlags.Instance, null, new[] { typeof(ActorStates) }, null);
        // HeroController.ResetMotion() and ResetAttacks() are private; the game's own HazardRespawn calls them to stop all hero movement and attacks
        private static readonly MethodInfo heroResetMotionMethod = typeof(HeroController).GetMethod(
            "ResetMotion", BindingFlags.NonPublic | BindingFlags.Instance, null, System.Type.EmptyTypes, null);
        private static readonly MethodInfo heroResetAttacksMethod = typeof(HeroController).GetMethod(
            "ResetAttacks", BindingFlags.NonPublic | BindingFlags.Instance, null, System.Type.EmptyTypes, null);

        // Climb platforms under "Boss Control/Plat Sets/Ascend Set", ordered bottom to top (top surface y in comments).
        // The two highest plats, Small (10) and Small (11) at y 151.8, sit on the 152 climb-success line and are left out.
        internal static readonly string[] ClimbPlatformNames = {
            "Radiant Plat Wide (2)",   //  1   50.4
            "Radiant Plat Small (4)",  //  2   56.8
            "Radiant Plat Thick (3)",  //  3   62.7
            "Radiant Plat Small (5)",  //  4   69.4
            "Radiant Plat Wide (3)",   //  5   75.8
            "Radiant Plat Thick (4)",  //  6   83.3
            "Radiant Plat Small (6)",  //  7   87.8
            "Radiant Plat Wide (4)",   //  8   93.6
            "Radiant Plat Small (9)",  //  9  100.0
            "Radiant Plat Thick (6)",  // 10  106.0
            "Radiant Plat Small (8)",  // 11  112.6
            "Radiant Plat Wide (6)",   // 12  119.1
            "Radiant Plat Thick (5)",  // 13  127.0
            "Radiant Plat Small (7)",  // 14  132.0
            "Radiant Plat Wide (5)",   // 15  137.8
            "Radiant Plat Small (12)", // 16  145.1
        };
        internal static readonly string[] ClimbPlatformLabels = ClimbPlatformNames
            .Select((name, i) => $"{i + 1} ({name.Split(' ')[2]})")
            .ToArray();

        private void OnEnable() {
            On.PlayMakerFSM.OnEnable += OnFsmEnable;
            On.GameManager.HazardRespawn += OnGameManagerHazardRespawn;
            On.HeroController.HazardRespawn += OnHazardRespawn;
            ModHooks.TakeDamageHook += OnTakeDamage;
            ModHooks.TakeHealthHook += OnTakeHealth;
            ModHooks.BeforeSceneLoadHook += OnBeforeSceneLoad;

            GameObject absRad = GameObject.Find("Absolute Radiance");
            if (absRad != null) {
                controlFSM = absRad.LocateMyFSM("Control");
                attackChoicesFSM = absRad.LocateMyFSM("Attack Choices");
                attackCommandsFSM = absRad.LocateMyFSM("Attack Commands");
                phaseControlFSM = absRad.LocateMyFSM("Phase Control");
                teleportFSM = absRad.LocateMyFSM("Teleport");
                controlFSM.GetAction<FloatCompare>("Ascend Cast", 3).float2.Value = 180;
                controlFSM.AddAction("Ascend Tele", new CallMethod{
                    behaviour = this,
                    methodName = "SetFirstClimbStarted",
                    parameters = new FsmVar[0],
                    everyFrame = false,
                });
            }

            if (controlFSM != null && (controlFSM.ActiveStateName == "Plat Setup" || controlFSM.ActiveStateName == "Ascend Cast"))
                firstClimbStarted = true;
        }

        private void OnDisable() {
            On.PlayMakerFSM.OnEnable -= OnFsmEnable;
            On.GameManager.HazardRespawn -= OnGameManagerHazardRespawn;
            On.HeroController.HazardRespawn -= OnHazardRespawn;
            ModHooks.TakeDamageHook -= OnTakeDamage;
            ModHooks.TakeHealthHook -= OnTakeHealth;
            ModHooks.BeforeSceneLoadHook -= OnBeforeSceneLoad;
            ResetSceneState();
        }

        private void OnDestroy() {
            On.PlayMakerFSM.OnEnable -= OnFsmEnable;
            On.GameManager.HazardRespawn -= OnGameManagerHazardRespawn;
            On.HeroController.HazardRespawn -= OnHazardRespawn;
            ModHooks.TakeDamageHook -= OnTakeDamage;
            ModHooks.TakeHealthHook -= OnTakeHealth;
            ModHooks.BeforeSceneLoadHook -= OnBeforeSceneLoad;
            ResetSceneState();
        }

        private string OnBeforeSceneLoad(string sceneName) {
            if (GameManager.instance != null && GameManager.instance.GetSceneNameString() == "GG_Radiance")
                ResetSceneState();

            return sceneName;
        }

        private void ResetSceneState() {
            StopAllCoroutines();
            ReleaseAbsRad();

            if (controlFSM != null) {
                controlFSM.GetAction<FloatCompare>("Ascend Cast", 3).float2.Value = 152;
                controlFSM.GetAction<WaitRandom>("Arena 2 Idle", 0).timeMin.Value = 1;
                controlFSM.GetAction<WaitRandom>("Arena 2 Idle", 0).timeMax.Value = 2;
                controlFSM.GetState("Ascend Tele").RemoveAction(4);
                if (controlFSM.ActiveStateName == "Arena 2 Idle") {
                    controlFSM.SetState("Arena 2 Idle");
                    phaseControlFSM?.SetState("Idle 4");

                    if (absRad != null) {
                        // Upon disabling the mod during plats phase, prevent Radiance from teleporting
                        // to the spot it currently occupies
                        if (66 <= absRad.transform.GetPositionX() && absRad.transform.GetPositionX() <= 67.5 && 49 <= absRad.transform.GetPositionY() && absRad.transform.GetPositionY() <= 50)
                            controlFSM.FsmVariables.GetFsmInt("Last Tele Pos").Value = 5;
                        else if (59.5 <= absRad.transform.GetPositionX() && absRad.transform.GetPositionX() <= 60.5 && 49 <= absRad.transform.GetPositionY() && absRad.transform.GetPositionY() <= 50.5)
                            controlFSM.FsmVariables.GetFsmInt("Last Tele Pos").Value = 6;
                        else if (52.2 <= absRad.transform.GetPositionX() && absRad.transform.GetPositionX() <= 53.3 && 47 <= absRad.transform.GetPositionY() && absRad.transform.GetPositionY() <= 48)
                            controlFSM.FsmVariables.GetFsmInt("Last Tele Pos").Value = 8;
                    }
                }
            }

            attackChoicesFSM?.SendEvent("ARENA 2 START");

            knight = null;
            absRad = null;
            absRadHealth = null;
            controlFSM = null;
            attackChoicesFSM = null;
            attackCommandsFSM = null;
            phaseControlFSM = null;
            teleportFSM = null;
            firstClimbStarted = false;
            climbReset = false;
            resetClimbInProgress = false;
            hazardDamage = false;
            lethalHazardDamage = false;
            overrideHazardRespawn = false;
            refreshHealthHud = false;
            manualResetPendingUntil = 0f;
        }

        public void Update() {
            if (climbReset) {
                if (absRad == null)
                    absRad = GameObject.Find("Absolute Radiance");
                if (absRad != null) {
                    if (absRadHealth == null)
                        absRadHealth = absRad.GetComponent<HealthManager>();
                    if (absRadHealth != null && absRadHealth.hp <= phaseControlFSM.FsmVariables.GetFsmInt("P5 Acend").Value) {
                        // Wait until Radiance's HP has drained down to the ascend threshold before letting it teleport again
                        ReleaseAbsRad();
                        controlFSM.SetState("Ascend Tele");
                        climbReset = false;
                    }
                }
            }
        }

        private void LateUpdate() {
            // Checked after Update so any same-frame hit (applied by FSMs during Update) is registered
            // before we decide the climb was successful, avoiding a false "success" particle burst
            bool teleportKeyPressed = AbsRadClimbPractice.globalSettings.keyBinds.TeleportPlatformKey.WasPressed ||
                AbsRadClimbPractice.globalSettings.keyBinds.TeleportPlatformBtn.WasPressed;
            bool resetStarted = false;

            if (firstClimbStarted) {
                bool resetKeyPressed = AbsRadClimbPractice.globalSettings.keyBinds.ResetClimbKey.WasPressed ||
                    AbsRadClimbPractice.globalSettings.keyBinds.ResetClimbBtn.WasPressed;
                if (knight == null)
                    knight = GameObject.Find("Knight");
                if (knight != null && !resetClimbInProgress && (knight.transform.position.y >= 152 ||
                    resetKeyPressed)) {
                    resetStarted = true;
                    if (resetKeyPressed) {
                        // Keeps hazard damage taken right after the keybind press attributed to this manual reset
                        manualResetPendingUntil = Time.time + 3f;
                        StartResetClimb(true);
                    } else {
                        StartResetClimb(successfulClimb: true);
                    }
                }
            }

            // A climb reset this frame wins over a teleport pressed on the same frame
            if (teleportKeyPressed && !resetStarted && !resetClimbInProgress)
                TeleportToClimbPlatform();

            if (!absRadStationary || absRad == null)
                return;

            absRad.transform.position = stationaryPosition;
            absRadBody.velocity = Vector2.zero;
            absRadBody.angularVelocity = 0f;
        }

        // Puts the knight standing on the center of the selected climb platform with full masks and a full Baldur Shell.
        // Does nothing unless that platform is currently solid, which is only the case from the climb phase onward
        // (Plat Setup makes the ascend plats appear; nothing hides them again except this mod's climb reset).
        private void TeleportToClimbPlatform() {
            HeroController HC = HeroController.instance;
            if (HC == null || GameManager.instance.isPaused || HC.cState.dead || HC.cState.hazardDeath || HC.cState.hazardRespawning || HC.cState.transitioning)
                return;

            GameObject ascendSet = GameObject.Find("Ascend Set");
            if (ascendSet == null)
                return;

            int index = Mathf.Clamp(AbsRadClimbPractice.globalSettings.teleportPlatform, 0, ClimbPlatformNames.Length - 1);
            Transform colliders = ascendSet.transform.Find(ClimbPlatformNames[index])?.Find("Colliders");
            // The radiant_plat FSM only activates "Colliders" once the plat has fully appeared
            if (colliders == null || !colliders.gameObject.activeInHierarchy)
                return;

            Collider2D[] platColliders = colliders.GetComponents<Collider2D>().Where(c => c.enabled && !c.isTrigger).ToArray();
            if (platColliders.Length == 0)
                return;

            UnityEngine.Bounds bounds = platColliders[0].bounds;
            foreach (Collider2D c in platColliders)
                bounds.Encapsulate(c.bounds);
            float x = bounds.center.x;
            float top = bounds.max.y;
            // Use the actual surface under the center in case the collider shape isn't flat-topped
            foreach (RaycastHit2D hit in Physics2D.RaycastAll(new Vector2(x, bounds.max.y + 0.5f), Vector2.down, bounds.size.y + 1f)) {
                if (platColliders.Contains(hit.collider)) {
                    top = hit.point.y;
                    break;
                }
            }

            // Same feet-on-surface formula as HeroController.FindGroundPoint
            Collider2D heroCollider = HC.GetComponent<Collider2D>();
            float y = top + heroCollider.bounds.extents.y - heroCollider.offset.y + 0.01f;

            // Stop whatever the knight was doing (jump, dash, wall slide, attack) so nothing carries over the teleport
            if (HC.cState.superDashing)
                HC.CancelSuperDash();
            heroResetMotionMethod.Invoke(HC, null);
            heroResetAttacksMethod.Invoke(HC, null);
            HC.ResetHardLandingTimer();
            HC.ResetAirMoves();

            HC.transform.position = new Vector3(x, y, HC.transform.position.z);
            HC.GetComponent<Rigidbody2D>().velocity = Vector2.zero;

            // Falling into the abyss from here should bring the knight back to this platform
            PlayerData.instance.SetHazardRespawn(new Vector3(x, y, 0f), HC.cState.facingRight);
            LowerAbyssPit(top);

            // Full masks; PlayerData.MaxHealth also sets blockerHits to 4 (full Baldur Shell)
            HC.MaxHealth();
            PlayerData.instance.SetInt("blockerHits", 4);
            // Redraws the shell (and its HUD icon) in case it was cracked or broken
            GameObject.Find("Blocker Shield")?.LocateMyFSM("Control")?.SendEvent("HERO REVIVED");

            GameCameras.instance?.cameraController?.PositionToHero(false);
        }

        // After a teleport downward, the abyss may already have risen past the target platform.
        // The game parks it about 2 units below the platform you're on, so keep it at least 3 below.
        private void LowerAbyssPit(float platformTop) {
            GameObject abyssPit = GameObject.Find("Abyss Pit");
            if (abyssPit == null)
                return;

            float maxY = platformTop - 3f;
            if (abyssPit.transform.position.y > maxY) {
                iTween.Stop(abyssPit);
                abyssPit.transform.SetPositionY(maxY);
            }
        }

        private void OnFsmEnable(On.PlayMakerFSM.orig_OnEnable orig, PlayMakerFSM self) {
            orig(self);

            if (controlFSM == null && self.FsmName == "Control" && self.gameObject.name == "Absolute Radiance") {
                controlFSM = self;
                controlFSM.GetAction<FloatCompare>("Ascend Cast", 3).float2.Value = 180;
                // Don't allow ResetClimb() until the first climb has started
                controlFSM.AddAction("Ascend Tele", new CallMethod{
                    behaviour = this,
                    methodName = "SetFirstClimbStarted",
                    parameters = new FsmVar[0],
                    everyFrame = false,
                });
            } else if (attackChoicesFSM == null && self.FsmName == "Attack Choices")
                attackChoicesFSM = self;
            else if (attackCommandsFSM == null && self.FsmName == "Attack Commands")
                attackCommandsFSM = self;
            else if (phaseControlFSM == null && self.FsmName == "Phase Control")
                phaseControlFSM = self;
            else if (teleportFSM == null && self.FsmName == "Teleport" && self.gameObject.name == "Absolute Radiance")
                teleportFSM = self;
        }

        private int OnTakeDamage(ref int hazardType, int damage) {
            hazardDamage = firstClimbStarted && IsHazardDeath(hazardType);
            // A hazard death during/right after a reset should still respawn at the practice spot, not the arena's normal checkpoint
            if (hazardDamage && (resetClimbInProgress ||
                Time.time <= manualResetPendingUntil ||
                AbsRadClimbPractice.globalSettings.keyBinds.ResetClimbKey.WasPressed ||
                AbsRadClimbPractice.globalSettings.keyBinds.ResetClimbBtn.WasPressed)) {
                overrideHazardRespawn = true;
                refreshHealthHud = true;
            }
            lethalHazardDamage = firstClimbStarted && IsHazardDeath(hazardType) &&
                damage >= PlayerData.instance.GetInt("health");
            return damage;
        }

        public int OnTakeHealth(int damage) {
            // Lethal hit: cancel the actual death and trigger a practice reset instead
            if (firstClimbStarted && damage >= PlayerData.instance.GetInt("health")) {
                if (damage > 1) {
                    PlayDoubleHitEffect(HeroController.instance);
                }
                overrideHazardRespawn |= lethalHazardDamage;
                refreshHealthHud |= hazardDamage;
                StartResetClimb();
                return 0;
            }
            // Non-lethal hit, but the "reset on any damage" practice setting is on
            if (firstClimbStarted && AbsRadClimbPractice.globalSettings.resetOnDamage && damage > 0) {
                if (damage > 1) {
                    PlayDoubleHitEffect(HeroController.instance);
                }
                overrideHazardRespawn |= hazardDamage;
                refreshHealthHud |= hazardDamage;
                StartResetClimb();
                return 0;
            }

            hazardDamage = false;
            lethalHazardDamage = false;
            return damage;
        }

        private bool IsHazardDeath(int hazardType) => hazardType == 2 || hazardType == 3 || hazardType == 5;

        // Play double-hit effect if it would have played if not for ClimbReset()
        private void PlayDoubleHitEffect(HeroController heroController) {
            heroController.damageEffectFSM.SendEvent("DAMAGE");
            if (heroController.takeHitDoublePrefab != null)
                UnityEngine.Object.Instantiate(heroController.takeHitDoublePrefab, heroController.transform.position, heroController.transform.rotation);
        }

        private IEnumerator OnHazardRespawn(On.HeroController.orig_HazardRespawn orig, HeroController self) {
            bool usePracticePosition = overrideHazardRespawn;
            if (usePracticePosition)
                self.SetHazardRespawn(new Vector3(59.6747f, 45.94264f, 0f), PlayerData.instance.hazardRespawnFacingRight);

            yield return orig(self);

            if (usePracticePosition) {
                // Restore the arena's own hazard respawn point now that this one-off respawn is done
                SetNormalHazardRespawn();
                overrideHazardRespawn = false;
            }
        }

        private void OnGameManagerHazardRespawn(On.GameManager.orig_HazardRespawn orig, GameManager self) {
            HeroController heroController = HeroController.instance;
            // Also covers hazard deaths that happen just as a manual reset starts, before overrideHazardRespawn gets set
            bool hazardReset = overrideHazardRespawn ||
                (heroController != null && heroController.cState.hazardDeath &&
                Time.time <= manualResetPendingUntil);
            if (hazardReset) {
                self.playerData.SetHazardRespawn(new Vector3(59.6747f, 45.94264f, 0f), self.playerData.hazardRespawnFacingRight);
                manualResetPendingUntil = 0f;
            }

            orig(self);
        }

        private IEnumerator RefreshHealthHud() {
            yield return null;

            // Forces the HUD's mask FSM to fully redraw against the current PlayerData health values
            if (HeroController.instance != null)
                HeroController.instance.proxyFSM.SendEvent("HeroCtrl-Respawned");

            refreshHealthHud = false;
        }

        private void SetNormalHazardRespawn() {
            GameObject radiance = absRad != null ? absRad : GameObject.Find("Absolute Radiance");
            GameObject hazard = radiance?.LocateMyFSM("Control")?.FsmVariables.GetFsmGameObject("P2A Hazard").Value;
            if (hazard != null)
                PlayerData.instance.SetHazardRespawn(hazard.transform.position, true);
        }

        private void StartResetClimb(bool initiatedByKeybind = false, bool successfulClimb = false) {
            if (resetClimbInProgress)
                return;

            resetClimbInProgress = true;
            StartCoroutine(ResetClimb(initiatedByKeybind, successfulClimb));
        }

        public void SetFirstClimbStarted() => firstClimbStarted = true;

        public IEnumerator ResetClimb(bool initiatedByKeybind = false, bool successfulClimb = false) {
            if (!resetClimbInProgress)
                resetClimbInProgress = true;

            HeroController HC = HeroController.instance;
            GameManager GM = GameManager.instance;
            PlayerData PD = PlayerData.instance;

            GameObject absRad = GameObject.Find("Absolute Radiance");
            GameObject knight = GameObject.Find("Knight");
            GameObject abyssPit = GameObject.Find("Abyss Pit");
            GameObject eyeBeamGlow = GameObject.Find("Eye Beam Glow");
            GameObject ascendBeam = GameObject.Find("Ascend Beam");


            HC.CancelHeroJump();
            HC.cState.doubleJumping = false;
            HC.GetComponent<Rigidbody2D>().velocity = Vector2.zero;
            HC.wallLocked = false; // otherwise the wall-jump kick keeps reapplying velocity every FixedUpdate
            HC.cState.recoiling = true;
            HC.cState.recoilingLeft = false;
            HC.cState.recoilingRight = false;
            HC.cState.recoilFrozen = false;
            HC.cState.invulnerable = false;
            HC.AffectedByGravity(true);
            HC.SetDamageMode(DamageMode.FULL_DAMAGE);
            // Recover from "knockback storage": a second hit's iframe timer can clear cState.recoiling after the
            // first timer already ran out, leaving hero_state stuck at no_input with gravity/control disabled
            if (HC.hero_state == ActorStates.no_input)
                heroSetStateMethod.Invoke(HC, new object[] { ActorStates.airborne });
            HC.enterWithoutInput = true;
            HC.IgnoreInput();
            SetNormalHazardRespawn();
            GM.TimePasses();
            GM.ResetSemiPersistentItems();

            int targetHealth = AbsRadClimbPractice.globalSettings.knightHealth;
            int currentHealth = PD.GetInt("health");
            if (currentHealth > targetHealth) {
                // Zero blue health first so TakeHealth reduces normal masks instead of absorbing into shield masks
                PD.SetInt("healthBlue", 0);
                // Unhook so this internal reset doesn't re-enter OnTakeHealth and trigger another reset/double-hit effect
                ModHooks.TakeHealthHook -= OnTakeHealth;
                HC.TakeHealth(currentHealth - targetHealth);
                ModHooks.TakeHealthHook += OnTakeHealth;
            } else if (currentHealth < targetHealth) {
                HC.AddHealth(targetHealth - currentHealth);
            }

            PD.SetInt("prevHealth", targetHealth);
            PD.SetInt("blockerHits", 4);
            PD.UpdateBlueHealth();
            HC.ClearMPSendEvents();

            // Put Radiance into Idle states in the FSMs and prevent her from progressing
            // to other states
            controlFSM.FsmVariables.GetFsmBool("Ascend Ready").Value = false;
            controlFSM.GetAction<WaitRandom>("Arena 2 Idle", 0).timeMin.Value = 100000f;
            controlFSM.GetAction<WaitRandom>("Arena 2 Idle", 0).timeMax.Value = 100000f;
            controlFSM.FsmVariables.GetFsmBool("Please Cast").Value = false;
            controlFSM.SetState("Arena 2 Idle");
            attackChoicesFSM.SendEvent("ARENA 1 END");
            attackCommandsFSM.SetState("Orb End");
            teleportFSM.SetState("Idle");
            teleportFSM.FsmVariables.GetFsmBool("Ascending").Value = false;

            knight.transform.SetPositionX(59.6747f);
            knight.transform.SetPositionY(45.94264f);
            HC.CancelHeroJump();
            HC.cState.doubleJumping = false;
            HC.GetComponent<Rigidbody2D>().velocity = Vector2.zero;

            if (successfulClimb)
                PlayClimbSuccessEffect(knight);

            if (abyssPit != null) {
                iTween.Stop(abyssPit);
                abyssPit.transform.position = new Vector3(61.77f, 30, 0);
            }
            eyeBeamGlow?.SetActive(false);
            ascendBeam?.LocateMyFSM("Control").SetState("Inert");
            GameObject.Find("Ascend Set")?.transform.GetComponentsInChildren<Transform>().ToList().ForEach(t => {
                if (t.gameObject != null && t.gameObject.name.Contains("Radiant Plat") && t.gameObject.LocateMyFSM("radiant_plat") != null) {
                    PlayMakerFSM radiantPlatFSM = t.gameObject.LocateMyFSM("radiant_plat");
                    switch (radiantPlatFSM.ActiveStateName) {
                        case "Out":
                            radiantPlatFSM.SetState("Disappeared");
                            break;
                        case "Appear 1":
                            radiantPlatFSM.SetState("Disappeared");
                            break;
                        case "Appear 2":
                            radiantPlatFSM.SendEvent("DISAPPEAR");
                            break;
                    }
                    t.gameObject.GetComponent<SpriteFlash>().CancelFlash();
                }
            });
            GameObject.Find("P2 SetA")?.transform.GetComponentsInChildren<Transform>().ToList().ForEach(t => {
                if (t.gameObject != null && t.gameObject.name.Contains("Radiant Plat") && t.gameObject.LocateMyFSM("radiant_plat") != null) {
                    PlayMakerFSM radiantPlatFSM = t.gameObject.LocateMyFSM("radiant_plat");
                    SpriteFlash spriteFlash = t.gameObject.GetComponent<SpriteFlash>();
                    switch (radiantPlatFSM.ActiveStateName) {
                        case "Pre Vanish":
                            radiantPlatFSM.SetState("Idle");
                            break;
                        case "Vanish Antic":
                            spriteFlash.CancelFlash();
                            radiantPlatFSM.SetState("Idle");
                            break;
                        case "Disappeared":
                            spriteFlash.CancelFlash();
                            radiantPlatFSM.SendEvent("APPEAR");
                            break;
                        case "Disappear":
                            spriteFlash.CancelFlash();
                            radiantPlatFSM.SendEvent("APPEAR");
                            break;
                    }
                }
            });
            GameObject.Find("CamLocks Ascend")?.SetActive(false);
            GameObject.Find("CamLock Final")?.SetActive(false);
            Resources.FindObjectsOfTypeAll<GameObject>()
                .FirstOrDefault(go => go.name == "CamLock A2" && go.scene.IsValid())?.SetActive(true);
            // Resources.FindObjectsOfTypeAll<GameObject>()
            //     .FirstOrDefault(go => go.name == "Halo" && go.scene.IsValid()).LocateMyFSM("Fader").SendEvent("UP");
            // Resources.FindObjectsOfTypeAll<GameObject>()
            //     .FirstOrDefault(go => go.name == teleportFSM.FsmVariables.GetFsmGameObject("Legs").Value.name && go.scene.IsValid())?.SetActive(true);
            // Resources.FindObjectsOfTypeAll<GameObject>()
            //     .FirstOrDefault(go => go.name == GameObject.Find("Absolute Radiance").LocateMyFSM("Teleport").FsmVariables.GetFsmGameObject("Legs").Value.name && go.scene.IsValid()).SetActive(true);
            // These triggers disable themselves once used; re-enable them via reflection so hazard respawn works again after a reset
            FindObjectsOfType<GameObject>().Where(go => go.name.Contains("Hazard Respawn Trigger v2") && go.transform.position.y >= 50f).ToList().ForEach(trigger => {
                HazardRespawnTrigger hazardRespawnTrigger = trigger.GetComponent<HazardRespawnTrigger>();
                hazardRespawnTrigger.GetType().GetField("inactive", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(hazardRespawnTrigger, false);
            });
            GameObject.Find("Ascend Respawns")?.SetActive(false);
            // Radiance's HP is set relative to the ascend threshold so the configured practice HP maps to the right phase
            absRad.GetComponent<HealthManager>().hp = phaseControlFSM.FsmVariables.GetFsmInt("P5 Acend").Value + AbsRadClimbPractice.globalSettings.radianceHealth;
            absRad.GetComponent<tk2dSpriteAnimator>()?.Play("Idle");
            string teleportStateName = "Tele 6"; // top mid
            switch (AbsRadClimbPractice.globalSettings.teleportPosition) {
                case TeleportPosition.TopRight:
                    teleportStateName = "Tele 5";
                    break;
                case TeleportPosition.TopLeft:
                    teleportStateName = "Tele 8";
                    break;
            }
            stationaryPosition = controlFSM.GetAction<SetVector3Value>(teleportStateName, 1).vector3Value.Value;
            absRadBody = absRad.GetComponent<Rigidbody2D>();
            originalBodyType = absRadBody.bodyType;
            originalConstraints = absRadBody.constraints;
            absRad.transform.SetPosition3D(stationaryPosition.x, stationaryPosition.y, stationaryPosition.z);
            absRadBody.bodyType = RigidbodyType2D.Kinematic;
            absRadBody.constraints = RigidbodyConstraints2D.FreezeAll;
            absRadBody.velocity = Vector2.zero;
            absRadBody.angularVelocity = 0f;
            absRadStationary = true;
            GameObject.Find("Blocker Shield")?.LocateMyFSM("Control").SendEvent("HERO REVIVED");

            int soul = AbsRadClimbPractice.globalSettings.soul;
            PlayMakerFSM soulOrbFSM = GameCameras.instance.soulOrbFSM;
            if (soulOrbFSM != null && soulOrbFSM.GetState("Idle") != null)
                soulOrbFSM.SetState("Idle");
            HC.SetMPCharge(Mathf.Min(soul, PD.GetInt("maxMP")));
            PD.SetInt("MPReserve", Mathf.Min(Mathf.Max(0, soul - PD.GetInt("maxMP")), PD.GetInt("MPReserveMax")));
            soulOrbFSM?.SendEvent("MP SET");
            GameManager.instance.soulVessel_fsm.SendEvent("MP RESERVE UP");

            if (refreshHealthHud)
                StartCoroutine(RefreshHealthHud());

            hazardDamage = false;
            lethalHazardDamage = false;
            resetClimbInProgress = false;
            climbReset = true;

            yield return null;
            HC.cState.recoiling = false;

            if (!initiatedByKeybind)
                yield return new WaitForSeconds(0.5f);
            HC.AcceptInput();

            yield break;
        }

        // Green particle burst confirming the climb threshold was crossed without taking a hit;
        // parented to the knight and held long enough for the camera to catch up after the reset teleport
        private void PlayClimbSuccessEffect(GameObject followTarget) {
            GameObject effectObj = new GameObject("ClimbSuccessEffect");
            effectObj.layer = followTarget.layer;
            effectObj.transform.SetParent(followTarget.transform, false);
            effectObj.transform.localPosition = Vector3.zero;

            ParticleSystem ps = effectObj.AddComponent<ParticleSystem>();
            var main = ps.main;
            const float lifetime = 2.5f;
            main.duration = 1f;
            main.loop = false;
            main.startLifetime = lifetime;
            main.startSpeed = 3f;
            main.startSize = 0.3f;
            main.startColor = Color.green;
            main.simulationSpace = ParticleSystemSimulationSpace.World;

            var emission = ps.emission;
            emission.rateOverTime = 0f;
            emission.SetBursts(new[] {
                new ParticleSystem.Burst(0f, 20),
                new ParticleSystem.Burst(0.3f, 20),
                new ParticleSystem.Burst(0.6f, 20),
            });

            var shape = ps.shape;
            shape.shapeType = ParticleSystemShapeType.Circle;
            shape.radius = 0.5f;

            var colorOverLifetime = ps.colorOverLifetime;
            colorOverLifetime.enabled = true;
            Gradient fadeGradient = new Gradient();
            fadeGradient.SetKeys(
                new[] { new GradientColorKey(Color.green, 0f), new GradientColorKey(Color.green, 1f) },
                new[] { new GradientAlphaKey(1f, 0f), new GradientAlphaKey(1f, 0.4f), new GradientAlphaKey(0f, 1f) }
            );
            colorOverLifetime.color = fadeGradient;

            ParticleSystemRenderer renderer = ps.GetComponent<ParticleSystemRenderer>();
            renderer.material = new Material(Shader.Find("Sprites/Default"));
            renderer.material.mainTexture = GetSoftCircleTexture();
            renderer.sortingOrder = 1000;

            ps.Play();
            UnityEngine.Object.Destroy(effectObj, main.duration + lifetime + 0.5f);
        }

        private static Texture2D softCircleTexture;

        private static Texture2D GetSoftCircleTexture() {
            if (softCircleTexture != null)
                return softCircleTexture;

            const int size = 64;
            Texture2D tex = new Texture2D(size, size, TextureFormat.ARGB32, false);
            Vector2 center = new Vector2(size / 2f, size / 2f);
            for (int y = 0; y < size; y++) {
                for (int x = 0; x < size; x++) {
                    float dist = Vector2.Distance(new Vector2(x + 0.5f, y + 0.5f), center);
                    float alpha = Mathf.Clamp01(1f - dist / center.x);
                    tex.SetPixel(x, y, new Color(1f, 1f, 1f, alpha * alpha));
                }
            }
            tex.Apply();
            softCircleTexture = tex;
            return tex;
        }

        private void ReleaseAbsRad() {
            absRadStationary = false;
            if (absRadBody == null)
                return;

            absRadBody.constraints = originalConstraints;
            absRadBody.bodyType = originalBodyType;
            absRadBody = null;
        }
    }
}