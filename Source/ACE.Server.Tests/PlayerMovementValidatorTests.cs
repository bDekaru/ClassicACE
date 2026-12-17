using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using ACE.Common;
using ACE.DatLoader;
using ACE.DatLoader.FileTypes;
using ACE.Entity;
using ACE.Entity.Enum;
using ACE.Entity.Enum.Properties;
using ACE.Entity.Models;
using ACE.Server.Managers;
using ACE.Server.Network.Sequence;
using ACE.Server.Physics;
using ACE.Server.Physics.Animation;
using ACE.Server.Physics.Collision;
using ACE.Server.WorldObjects;
using ACE.Server.WorldObjects.Entity;
using ACE.Server.WorldObjects.Managers;

namespace ACE.Server.Tests
{
    [TestClass]
    public class PlayerMovementValidatorTests
    {
        private static MasterConfiguration prevConfig;
        private static PortalDatDatabase prevPortalDat;

        private const uint StubMotionTableId = 0x09000001;

        private static readonly FieldInfo PortalDatBackingField = typeof(DatManager).GetField("<PortalDat>k__BackingField", BindingFlags.Static | BindingFlags.NonPublic);
        private static readonly FieldInfo SecondaryAttrTableField = typeof(PortalDatDatabase).GetField("<SecondaryAttributeTable>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo SkillTableField = typeof(PortalDatDatabase).GetField("<SkillTable>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo SpellTableField = typeof(PortalDatDatabase).GetField("<SpellTable>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo RegionDescField = typeof(PortalDatDatabase).GetField("<RegionDesc>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo BiotaBackingField = typeof(WorldObject).GetField("<Biota>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo BiotaLockField = typeof(WorldObject).GetField("BiotaDatabaseLock", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        private static readonly FieldInfo AttributesBackingField = typeof(Creature).GetField("Attributes", BindingFlags.Instance | BindingFlags.Public);
        private static readonly FieldInfo VitalsBackingField = typeof(Creature).GetField("Vitals", BindingFlags.Instance | BindingFlags.Public);
        private static readonly FieldInfo SkillsBackingField = typeof(Creature).GetField("Skills", BindingFlags.Instance | BindingFlags.Public);
        private static readonly FieldInfo EquippedObjectsField = typeof(Creature).GetField("<EquippedObjects>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo SequencesBackingField = typeof(WorldObject).GetField("<Sequences>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo PhysicsObjBackingField = typeof(WorldObject).GetField("<PhysicsObj>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic);

        [ClassInitialize]
        public static void ClassInitialize(TestContext context)
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

            prevConfig = ConfigManager.Config;
            var config = new MasterConfiguration();
            config.Server.WorldRuleset = Ruleset.CustomDM;
            ConfigManager.Initialize(config);

            prevPortalDat = DatManager.PortalDat;
            var stubPortalDat = (PortalDatDatabase)RuntimeHelpers.GetUninitializedObject(typeof(PortalDatDatabase));
            SecondaryAttrTableField.SetValue(stubPortalDat, new SecondaryAttributeTable());
            SpellTableField.SetValue(stubPortalDat, new SpellTable());
            RegionDescField.SetValue(stubPortalDat, new RegionDesc());
            var skillTable = new SkillTable();
            skillTable.SkillBaseHash[(uint)Skill.Run] = new ACE.DatLoader.Entity.SkillBase(new ACE.DatLoader.Entity.SkillFormula(PropertyAttribute.Coordination, PropertyAttribute.Quickness, 3));
            skillTable.SkillBaseHash[(uint)Skill.Jump] = new ACE.DatLoader.Entity.SkillBase(new ACE.DatLoader.Entity.SkillFormula(PropertyAttribute.Strength, PropertyAttribute.Coordination, 2));
            SkillTableField.SetValue(stubPortalDat, skillTable);
            SeedHumanMotionTable(stubPortalDat);
            PortalDatBackingField.SetValue(null, stubPortalDat);

            PropertyManager.ModifyBool("enforce_player_movement", true);
        }

        [ClassCleanup]
        public static void ClassCleanup()
        {
            PortalDatBackingField.SetValue(null, prevPortalDat);

            if (prevConfig != null)
                ConfigManager.Initialize(prevConfig);
        }

        private static void SeedHumanMotionTable(PortalDatDatabase portalDat)
        {
            var fileCache = new ConcurrentDictionary<uint, FileType>();
            typeof(DatDatabase).GetField("<FileCache>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(portalDat, fileCache);

            var table = new ACE.DatLoader.FileTypes.MotionTable();
            void AddCycle(MotionCommand motion, float x, float y)
            {
                var data = new ACE.DatLoader.Entity.MotionData();
                typeof(ACE.DatLoader.Entity.MotionData).GetProperty(nameof(data.Velocity)).SetValue(data, new Vector3(x, y, 0.0f));
                var key = ((uint)MotionCommand.NonCombat << 16) | ((uint)motion & 0xFFFFFF);
                table.Cycles[key] = data;
                table.Modifiers[key] = data;
            }

            AddCycle(MotionCommand.WalkForward, 0.0f, 2.602f);
            AddCycle(MotionCommand.RunForward, 0.0f, 4.000f);
            AddCycle(MotionCommand.SideStepRight, MotionInterp.SidestepAnimSpeed, 0.0f);
            fileCache[StubMotionTableId] = table;
        }

        [TestMethod]
        public void DefaultProperties_UnifiedEnforcePlayerMovementDefaultsTrue()
        {
            Assert.IsTrue(DefaultPropertyManager.DefaultBooleanProperties.ContainsKey("enforce_player_movement"));
            Assert.IsTrue(DefaultPropertyManager.DefaultBooleanProperties["enforce_player_movement"].Item);
            Assert.IsFalse(DefaultPropertyManager.DefaultBooleanProperties.ContainsKey("enforce_player_movement_speed"));
            Assert.IsFalse(DefaultPropertyManager.DefaultBooleanProperties.ContainsKey("enforce_player_movement_kick"));
        }

        [TestMethod]
        public void SequenceStamps_GatePositionAndControlCorrectly()
        {
            var server = new MovementStamps(instance: 4, teleport: 2, forcePosition: 7);

            var current = new MovementStamps(4, 2, 7);
            Assert.IsTrue(PlayerMovementValidator.AreControlStampsCurrent(current, server));
            Assert.IsTrue(PlayerMovementValidator.ArePositionStampsCurrent(current, server));

            // Stale ForcePosition (in-flight packet across a rollback or Blink): keep MoveToState key controls, drop position/jump.
            var staleForce = new MovementStamps(4, 2, 6);
            Assert.IsTrue(PlayerMovementValidator.AreControlStampsCurrent(staleForce, server));
            Assert.IsFalse(PlayerMovementValidator.ArePositionStampsCurrent(staleForce, server));

            // Stale Teleport or Instance: drop both controls and positions.
            var staleTeleport = new MovementStamps(4, 1, 7);
            Assert.IsFalse(PlayerMovementValidator.AreControlStampsCurrent(staleTeleport, server));
            Assert.IsFalse(PlayerMovementValidator.ArePositionStampsCurrent(staleTeleport, server));

            var staleInstance = new MovementStamps(3, 2, 7);
            Assert.IsFalse(PlayerMovementValidator.AreControlStampsCurrent(staleInstance, server));
            Assert.IsFalse(PlayerMovementValidator.ArePositionStampsCurrent(staleInstance, server));
        }

        [TestMethod]
        public void IsFinitePosition_RejectsNullOriginZeroAndNonFiniteFloats()
        {
            Assert.IsFalse(PlayerMovementValidator.IsFinitePosition(null));
            Assert.IsFalse(PlayerMovementValidator.IsFinitePosition(new Position()));
            Assert.IsFalse(PlayerMovementValidator.IsFinitePosition(new Position(0xA9B40000, 10, 10, 0, 0, 0, 0, 1, relativePos: true)));
            Assert.IsFalse(PlayerMovementValidator.IsFinitePosition(new Position(0xA9B40019, float.NaN, 10, 0, 0, 0, 0, 1)));
            Assert.IsFalse(PlayerMovementValidator.IsFinitePosition(new Position(0xA9B40019, 10, 10, float.PositiveInfinity, 0, 0, 0, 1)));
            Assert.IsFalse(PlayerMovementValidator.IsFinitePosition(new Position(0xA9B40019, 10, 10, 0, 0, 0, float.NaN, 1)));
            Assert.IsTrue(PlayerMovementValidator.IsFinitePosition(new Position(0xA9B40019, 84, 7.1f, 94, 0, 0, 0, 1)));
        }

        [TestMethod]
        public void EvaluateHorizontalStep_IsInvariantToPacketSplittingAndBlocksFloodSpeedhack()
        {
            const float MaxSpeed = 10.0f;

            // 1 packet of 10m in 1.0s
            var okSingle = PlayerMovementValidator.EvaluateHorizontalStep(
                10.0f, MaxSpeed, 1.0, false, 0f, 0f, false, 0.0,
                out _, out var debtSingle, out _);
            Assert.IsTrue(okSingle);

            // 20 packets of 0.5m at 20 Hz (e.g. crossing terrain triangles) -> identical cumulative debt, zero false positives
            var debtMulti = 0.0;
            for (var i = 0; i < 20; i++)
            {
                var ok = PlayerMovementValidator.EvaluateHorizontalStep(
                    0.5f, MaxSpeed, 0.05, false, 0f, 0f, false, debtMulti,
                    out _, out debtMulti, out _);
                Assert.IsTrue(ok);
            }

            Assert.AreEqual(debtSingle, debtMulti, 1e-5);

            // Packet-flood +25% speedhack (20 packets/sec of 0.625m = 12.5 m/s) -> caught within ~4 seconds despite tiny per-packet steps
            var floodDebt = 0.0;
            var caught = false;
            for (var i = 0; i < 80; i++)
            {
                if (!PlayerMovementValidator.EvaluateHorizontalStep(
                    0.625f, MaxSpeed, 0.05, false, 0f, 0f, false, floodDebt,
                    out _, out floodDebt, out _))
                {
                    caught = true;
                    break;
                }
            }

            Assert.IsTrue(caught, "Sustained +25% packet-flood speedhack must exceed TimeDebt threshold.");
        }

        [TestMethod]
        public void EvaluateHorizontalStep_AbsorbsPacketLossRetransmissionBurstWithoutFalsePositive()
        {
            const float MaxSpeed = 10.0f;
            var debt = 0.0;

            // ~3.9s packet-loss stall followed by four queued 1.0s (10m) packets arriving 1ms apart
            Assert.IsTrue(PlayerMovementValidator.EvaluateHorizontalStep(
                10.0f, MaxSpeed, 3.85, false, 0f, 0f, false, debt, out _, out debt, out var r1), r1);
            Assert.IsTrue(PlayerMovementValidator.EvaluateHorizontalStep(
                10.0f, MaxSpeed, 0.001, false, 0f, 0f, false, debt, out _, out debt, out var r2), r2);
            Assert.IsTrue(PlayerMovementValidator.EvaluateHorizontalStep(
                10.0f, MaxSpeed, 0.001, false, 0f, 0f, false, debt, out _, out debt, out var r3), r3);
            Assert.IsTrue(PlayerMovementValidator.EvaluateHorizontalStep(
                10.0f, MaxSpeed, 0.001, false, 0f, 0f, false, debt, out _, out debt, out var r4), r4);
        }

        [TestMethod]
        public void EvaluateHorizontalStep_StationaryIdleClampsCreditAndBlocksSingleOrBurstBlink()
        {
            const float MaxSpeed = 10.0f;

            // Single-packet 20m grounded blink in 1.0s exceeds single-step cap immediately.
            var singleBlink = PlayerMovementValidator.EvaluateHorizontalStep(
                20.0f, MaxSpeed, 1.0, false, 0f, 0f, false, -2.0,
                out _, out _, out _);
            Assert.IsFalse(singleBlink);

            // Stationary idle sample sheds deep lag credit down to -IdleCreditCapSeconds (-0.55s), blocking a 2-packet 20m blink burst.
            Assert.IsTrue(PlayerMovementValidator.EvaluateHorizontalStep(
                0.0f, MaxSpeed, 5.0, false, 0f, 0f, stationaryIdle: true, currentTimeDebt: -2.0,
                out _, out var idleDebt, out _));
            Assert.AreEqual(-PlayerMovementValidator.IdleCreditCapSeconds, idleDebt, 1e-5);

            // Immediately attempting two 10m packets in 2ms (2.0s of travel with only 0.55s credit -> +1.45s debt) fails on packet 2.
            Assert.IsTrue(PlayerMovementValidator.EvaluateHorizontalStep(
                10.0f, MaxSpeed, 0.001, false, 0f, 0f, false, idleDebt, out _, out var debt1, out _));
            Assert.IsFalse(PlayerMovementValidator.EvaluateHorizontalStep(
                10.0f, MaxSpeed, 0.001, false, 0f, 0f, false, debt1, out _, out _, out _));
        }

        [TestMethod]
        public void EvaluateHorizontalStep_AllowsLongAirborneDropAcrossDeepShaft()
        {
            const float MaxSpeed = 10.0f;

            // Jumping horizontally at 10 m/s with Vz=5 m/s across a 54m vertical drop (~3.3s flight, ~33m single airborne-to-landing packet)
            var ok = PlayerMovementValidator.EvaluateHorizontalStep(
                33.0f, MaxSpeed, 3.35, airborneOrDropping: true, activeJumpVz: 5.0f, deltaZ: -54.0f,
                stationaryIdle: false, currentTimeDebt: 0.0,
                out _, out _, out var reason);

            Assert.IsTrue(ok, reason);
        }

        [TestMethod]
        public void EvaluateHorizontalStep_NormalCadenceWallBumpDoesNotBankStallCreditForSpeedBurst()
        {
            const float MaxSpeed = 6.5f;
            var debt = 0.0;

            // Holding forward against a wall or creeping slowly over ten normal 0.5s intervals must clamp credit at -IdleCreditCapSeconds (-0.55s).
            for (var i = 0; i < 10; i++)
            {
                Assert.IsTrue(PlayerMovementValidator.EvaluateHorizontalStep(
                    0.10f, MaxSpeed, 0.50, airborneOrDropping: false, activeJumpVz: 0f, deltaZ: 0f,
                    stationaryIdle: false, currentTimeDebt: debt,
                    out _, out debt, out var slowReason), slowReason);
            }

            Assert.AreEqual(-PlayerMovementValidator.IdleCreditCapSeconds, debt, 1e-5);

            // Immediately attempting a 9.78m short-hop speed burst in 0.89s (11.0 m/s on a 6.5 m/s character) is rejected.
            var burstAccepted = PlayerMovementValidator.EvaluateHorizontalStep(
                9.78f, MaxSpeed, 0.89, airborneOrDropping: true, activeJumpVz: 3.05f, deltaZ: 0f,
                stationaryIdle: false, currentTimeDebt: debt,
                out _, out _, out _);

            Assert.IsFalse(burstAccepted);
        }

        [TestMethod]
        public void CheckHorizontalBudget_BlocksStationaryReadyBlinkWhileAllowingPostStopDeceleration()
        {
            var player = CreateLocomotionTestPlayer(470, HoldKey.Run, MotionCommand.WalkForward, out var cell);
            var startPos = new Position(cell.ID, 48f, 35f, 0.005f, 0f, 0f, 0f, 1f);
            player.MovementValidator.OnServerPositionSet(player, startPos, 100.0);

            // Running step followed by stopping to Ready at t = 101.0s
            var stopPos = new Position(cell.ID, 48f, 39f, 0.005f, 0f, 0f, 0f, 1f);
            Assert.IsTrue(player.MovementValidator.CheckHorizontalBudget(
                player, stopPos, 101.0, clientContact: true, out _, out _, out _, out var debt1, out var r1), r1);
            player.MovementValidator.CommitAcceptedMove(player, stopPos, 101.0, debt1, SupportKind.Walkable, clientContact: true);

            var minterp = player.PhysicsObj.get_minterp();
            minterp.RawState.ForwardCommand = (uint)MotionCommand.Ready;
            player.MovementValidator.OnMoveToState(101.0, player, wasStationaryBefore: false);

            // Trailing 0.84m stopping-deceleration autonomous packet 1.0s after key-up is allowed inside ReadyDecelGraceSeconds.
            var decelPos = new Position(cell.ID, 48f, 39.84f, 0.005f, 0f, 0f, 0f, 1f);
            Assert.IsTrue(player.MovementValidator.CheckHorizontalBudget(
                player, decelPos, 102.0, clientContact: true, out _, out _, out _, out var debt2, out var r2), r2);
            player.MovementValidator.CommitAcceptedMove(player, decelPos, 102.0, debt2, SupportKind.Walkable, clientContact: true);

            // Standing in Ready past ReadyDecelGraceSeconds and blinking 2.32m without any locomotion command is rejected.
            var blinkPos = new Position(cell.ID, 48f, 42.16f, 0.005f, 0f, 0f, 0f, 1f);
            var blinkOk = player.MovementValidator.CheckHorizontalBudget(
                player, blinkPos, 104.0, clientContact: true, out _, out _, out _, out _, out var blinkReason);

            Assert.IsFalse(blinkOk);
            StringAssert.Contains(blinkReason, "stationary Ready move");
        }

        [TestMethod]
        public void ClientMemorySkillTamper_BlocksBothExtremeAndSubtleRunSkillInflation()
        {
            ConfigManager.Config.Server.WorldRuleset = Ruleset.CustomDM;

            // 1. Unmodified high-level Run=470 player running straight forward for 30s passes cleanly, and diagonal W+C strafing passes cleanly.
            var legitHigh = CreateLocomotionTestPlayer(470, HoldKey.Run, MotionCommand.WalkForward, out var cell);
            legitHigh.MovementValidator.OnServerPositionSet(legitHigh, new Position(cell.ID, 0f, 0f, 0.005f, 0f, 0f, 0f, 1f), 100.0);
            var legitSpeed470 = (float)MovementSystem.GetRunRate(0f, 470, 1.5f) * 4.0f;
            var y = 0.0f;
            for (var step = 1; step <= 30; step++)
            {
                y += legitSpeed470;
                var nextPos = new Position(cell.ID, 0f, y, 0.005f, 0f, 0f, 0f, 1f);
                Assert.IsTrue(legitHigh.MovementValidator.CheckHorizontalBudget(
                    legitHigh, nextPos, 100.0 + step, clientContact: true, out _, out _, out _, out var debt, out var r), r);
                legitHigh.MovementValidator.CommitAcceptedMove(legitHigh, nextPos, 100.0 + step, debt, SupportKind.Walkable, clientContact: true);
            }

            // Diagonal W+C running (SideStepCommand active) allows full root-motion vector sum.
            legitHigh.PhysicsObj.get_minterp().RawState.SideStepCommand = (uint)MotionCommand.SideStepRight;
            var legitSideSpeed = Math.Min(MotionInterp.SidestepAnimSpeed * MotionInterp.MaxSidestepAnimRate, MotionInterp.WalkAnimSpeed * MotionInterp.SidestepFactor * (float)MovementSystem.GetRunRate(0f, 470, 1.5f));
            var diagPos = new Position(cell.ID, legitSideSpeed, y + legitSpeed470, 0.005f, 0f, 0f, 0f, 1f);
            Assert.IsTrue(legitHigh.MovementValidator.CheckHorizontalBudget(
                legitHigh, diagPos, 131.0, clientContact: true, out _, out _, out _, out _, out var diagReason), diagReason);

            // 2. Extreme client-memory Run tamper: server Run=470 (7.81 m/s), client memory set to Run=800 (18.00 m/s) -> caught on very first 1s packet.
            var extremePlayer = CreateLocomotionTestPlayer(470, HoldKey.Run, MotionCommand.WalkForward, out var extremeCell);
            extremePlayer.MovementValidator.OnServerPositionSet(extremePlayer, new Position(extremeCell.ID, 0f, 0f, 0.005f, 0f, 0f, 0f, 1f), 200.0);
            var tampered800Speed = (float)MovementSystem.GetRunRate(0f, 800, 1.5f) * 4.0f;
            var extremeOk = extremePlayer.MovementValidator.CheckHorizontalBudget(
                extremePlayer, new Position(extremeCell.ID, 0f, tampered800Speed, 0.005f, 0f, 0f, 0f, 1f), 201.0,
                clientContact: true, out _, out _, out _, out _, out _);
            Assert.IsFalse(extremeOk, "Extreme Run=800 client memory tamper must be rejected on the first 1.0s packet.");

            // 3. Subtle mid-level client-memory Run tamper: server Run=200 (5.933 m/s), client memory nudged +30 to Run=230 (6.197 m/s, +4.4%).
            var subtleMid = CreateLocomotionTestPlayer(200, HoldKey.Run, MotionCommand.WalkForward, out var midCell);
            subtleMid.MovementValidator.OnServerPositionSet(subtleMid, new Position(midCell.ID, 0f, 0f, 0.005f, 0f, 0f, 0f, 1f), 300.0);
            var tampered230Speed = (float)MovementSystem.GetRunRate(0f, 230, 1.5f) * 4.0f;
            var caughtMidAtStep = -1;
            var midY = 0.0f;
            for (var step = 1; step <= 45; step++)
            {
                midY += tampered230Speed;
                var pos = new Position(midCell.ID, 0f, midY, 0.005f, 0f, 0f, 0f, 1f);
                if (!subtleMid.MovementValidator.CheckHorizontalBudget(subtleMid, pos, 300.0 + step, clientContact: true, out _, out _, out _, out var debt, out _))
                {
                    caughtMidAtStep = step;
                    break;
                }
                subtleMid.MovementValidator.CommitAcceptedMove(subtleMid, pos, 300.0 + step, debt, SupportKind.Walkable, clientContact: true);
            }
            Assert.IsTrue(caughtMidAtStep > 0, "Subtle +30 Run skill tamper (200 -> 230, +4.4% speed) must exceed TimeDebt and roll back.");

            // 4. Subtle high-level client-memory Run tamper: server Run=470 (7.811 m/s), client memory nudged +70 to Run=540 (8.040 m/s, +2.9%).
            var subtleHigh = CreateLocomotionTestPlayer(470, HoldKey.Run, MotionCommand.WalkForward, out var highCell);
            subtleHigh.MovementValidator.OnServerPositionSet(subtleHigh, new Position(highCell.ID, 0f, 0f, 0.005f, 0f, 0f, 0f, 1f), 400.0);
            var tampered540Speed = (float)MovementSystem.GetRunRate(0f, 540, 1.5f) * 4.0f;
            var caughtHighAtStep = -1;
            var highY = 0.0f;
            for (var step = 1; step <= 80; step++)
            {
                highY += tampered540Speed;
                var pos = new Position(highCell.ID, 0f, highY, 0.005f, 0f, 0f, 0f, 1f);
                if (!subtleHigh.MovementValidator.CheckHorizontalBudget(subtleHigh, pos, 400.0 + step, clientContact: true, out _, out _, out _, out var debt, out _))
                {
                    caughtHighAtStep = step;
                    break;
                }
                subtleHigh.MovementValidator.CommitAcceptedMove(subtleHigh, pos, 400.0 + step, debt, SupportKind.Walkable, clientContact: true);
            }
            Assert.IsTrue(caughtHighAtStep > 0, "Subtle high-level Run tamper (470 -> 540, +2.9% speed) must no longer hide inside diagonal strafe slack.");
        }

        [TestMethod]
        public void ClientMemorySkillTamper_ClampsAndForceSyncsExtremeAndSubtleJumpAndRunJumpTampering()
        {
            ConfigManager.Config.Server.WorldRuleset = Ruleset.CustomDM;
            var player = CreateLocomotionTestPlayer(470, HoldKey.Run, MotionCommand.WalkForward, out var cell);
            var startPos = new Position(cell.ID, 10f, 10f, 0.005f, 0f, 0f, 0f, 1f);
            player.MovementValidator.OnServerPositionSet(player, startPos, 100.0);

            var legitMaxHoriz = (float)MovementSystem.GetRunRate(0f, 470, 1.5f) * 4.0f;
            var legitVz = MathF.Sqrt(MovementSystem.GetJumpHeight(0f, 460, 1.0f, 1.5f) * 19.6f);

            // 1. Unmodified Jump=460, Run=470 full-power jump passes untouched with forceSyncClient == false.
            var legitJump = new ACE.Server.Network.Structure.JumpPack
            {
                Extent = 1.0f,
                Velocity = new Vector3(0f, legitMaxHoriz, legitVz),
                Position = startPos
            };
            Assert.IsTrue(player.MovementValidator.ValidateAndClampJump(player, legitJump, 100.5, out var legitSync));
            Assert.IsFalse(legitSync);
            Assert.AreEqual(legitVz, legitJump.Velocity.Z, 1e-4f);

            // 2. Subtle client-memory Jump tamper: server Jump=460 (Vz=8.695 m/s), client memory set +25 to Jump=485 (Vz=8.855 m/s, +0.160 m/s) -> clamped AND force-synced on takeoff!
            player.MovementValidator.OnServerPositionSet(player, startPos, 110.0);
            var subtleTamperedVz = MathF.Sqrt(MovementSystem.GetJumpHeight(0f, 485, 1.0f, 1.5f) * 19.6f);
            var subtleJump = new ACE.Server.Network.Structure.JumpPack
            {
                Extent = 1.0f,
                Velocity = new Vector3(0f, legitMaxHoriz, subtleTamperedVz),
                Position = startPos
            };
            Assert.IsTrue(player.MovementValidator.ValidateAndClampJump(player, subtleJump, 110.5, out var subtleSync));
            Assert.IsTrue(subtleSync, "Subtle +25 Jump skill tamper (460 -> 485) must trigger forceSyncClient on takeoff.");
            Assert.AreEqual(legitVz, subtleJump.Velocity.Z, 1e-3f);

            // 3. Subtle client-memory Run tamper exposed on running jump takeoff: server Run=470, client memory set +20 to Run=490 -> horizontal velocity clamped!
            player.MovementValidator.OnServerPositionSet(player, startPos, 120.0);
            var subtleTamperedHoriz = (float)MovementSystem.GetRunRate(0f, 490, 1.5f) * 4.0f;
            var subtleRunJump = new ACE.Server.Network.Structure.JumpPack
            {
                Extent = 1.0f,
                Velocity = new Vector3(0f, subtleTamperedHoriz, legitVz),
                Position = startPos
            };
            Assert.IsTrue(player.MovementValidator.ValidateAndClampJump(player, subtleRunJump, 120.5, out _));
            Assert.AreEqual(legitMaxHoriz, subtleRunJump.Velocity.Y, 1e-3f);

            // 4. Extreme client-memory Jump=2000 tamper -> clamped to Jump=460 Vz, force-synced, and any airborne position above Jump=460 apex ceiling is rolled back.
            player.MovementValidator.OnServerPositionSet(player, startPos, 130.0);
            var extremeTamperedVz = MathF.Sqrt(MovementSystem.GetJumpHeight(0f, 2000, 1.0f, 1.5f) * 19.6f);
            var extremeJump = new ACE.Server.Network.Structure.JumpPack
            {
                Extent = 1.0f,
                Velocity = new Vector3(0f, legitMaxHoriz, extremeTamperedVz),
                Position = startPos
            };
            Assert.IsTrue(player.MovementValidator.ValidateAndClampJump(player, extremeJump, 130.5, out var extremeSync));
            Assert.IsTrue(extremeSync);
            Assert.AreEqual(legitVz, extremeJump.Velocity.Z, 1e-3f);

            var forgedHighAirPos = new Position(cell.ID, 10f, 14f, 6.0f, 0f, 0f, 0f, 1f);
            Assert.IsFalse(player.MovementValidator.CheckVerticalAndSupport(
                player, forgedHighAirPos, 131.2, SupportKind.None, out var apexReason));
            StringAssert.Contains(apexReason, "ceiling");
        }

        [TestMethod]
        public void RedTeam_QuaternionNormCellBoundsAndMotionSpeedPoisoningAreRejected()
        {
            // Zero-norm and scaled quaternions pass float.IsFinite() individually, so IsFinitePosition must reject non-unit norms.
            Assert.IsFalse(PlayerMovementValidator.IsFinitePosition(new Position(0x019E0114, 10f, 10f, 0f, 0f, 0f, 0f, 0f, relativePos: true)));
            Assert.IsFalse(PlayerMovementValidator.IsFinitePosition(new Position(0x019E0114, 10f, 10f, 0f, 0f, 0f, 0f, 10f, relativePos: true)));

            // Extreme finite coordinates that would overflow SquaredDistanceTo() to Infinity/NaN
            Assert.IsFalse(PlayerMovementValidator.IsFinitePosition(new Position(0x019E0114, 1e20f, 10f, 0f, 0f, 0f, 0f, 1f, relativePos: true)));

            // Invalid outdoor cell IDs in the unmapped 0x0041..0x00FF gap
            Assert.IsFalse(PlayerMovementValidator.IsFinitePosition(new Position(0xC6A90041, 10f, 10f, 42f, 0f, 0f, 0f, 1f, relativePos: true)));
            Assert.IsFalse(PlayerMovementValidator.IsFinitePosition(new Position(0xC6A900FF, 10f, 10f, 42f, 0f, 0f, 0f, 1f, relativePos: true)));

            // Outdoor sub-cell hitbox-ghost / memory-poke coordinate mismatch (e.g. cell 0x000A [24..48, 24..48] with X=49.57 or X=180.0)
            Assert.IsTrue(PlayerMovementValidator.IsConsistentOutdoorCellCoordinate(new Position(0xC6A9000A, 45.92f, 35.32f, 42f, 0f, 0f, 0f, 1f, relativePos: true)));
            Assert.IsFalse(PlayerMovementValidator.IsConsistentOutdoorCellCoordinate(new Position(0xC6A9000A, 49.57f, 25.74f, 42f, 0f, 0f, 0f, 1f, relativePos: true)));
            Assert.IsFalse(PlayerMovementValidator.IsConsistentOutdoorCellCoordinate(new Position(0xC6A90001, 180.0f, 180.0f, 42f, 0f, 0f, 0f, 1f, relativePos: true)));

            // RawMotionState speed poisoning via forged MoveToState (NaN / Infinity / 5000x)
            var netRaw = new ACE.Server.Network.Structure.RawMotionState
            {
                ForwardCommand = MotionCommand.WalkForward,
                ForwardSpeed = float.NaN,
                SidestepCommand = MotionCommand.SideStepRight,
                SidestepSpeed = 5000.0f,
                TurnCommand = MotionCommand.TurnRight,
                TurnSpeed = float.PositiveInfinity
            };
            var serverRaw = new RawMotionState();
            serverRaw.SetState(netRaw);
            Assert.AreEqual(1.0f, serverRaw.ForwardSpeed, 1e-5f);
            Assert.AreEqual(10.0f, serverRaw.SideStepSpeed, 1e-5f);
            Assert.AreEqual(1.0f, serverRaw.TurnSpeed, 1e-5f);
        }

        [TestMethod]
        public void RedTeam_DisconnectedIndoorEnvCellSpoofBlockedWhileConnectedPortalAllowed()
        {
            static ACE.DatLoader.Entity.CellPortal MakePortal(ushort otherCellId)
            {
                using var ms = new MemoryStream();
                using (var w = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true))
                {
                    w.Write((ushort)0);
                    w.Write((ushort)0);
                    w.Write(otherCellId);
                    w.Write((ushort)0);
                }
                ms.Position = 0;
                using var r = new BinaryReader(ms);
                var portal = new ACE.DatLoader.Entity.CellPortal();
                portal.Unpack(r);
                return portal;
            }

            var roomA = new ACE.Server.Physics.Common.EnvCell
            {
                ID = 0x019E0101,
                Portals = new List<ACE.DatLoader.Entity.CellPortal> { MakePortal(0x0102) }
            };
            var roomBConnected = new ACE.Server.Physics.Common.EnvCell
            {
                ID = 0x019E0102,
                Portals = new List<ACE.DatLoader.Entity.CellPortal> { MakePortal(0x0101) }
            };
            var lockedVaultDisconnected = new ACE.Server.Physics.Common.EnvCell
            {
                ID = 0x019E013B,
                Portals = new List<ACE.DatLoader.Entity.CellPortal>()
            };
            var outdoorCell = new ACE.Server.Physics.Common.LandCell { ID = 0x019E0001 };

            Assert.IsTrue(PlayerMovementValidator.AreCellsDirectlyConnected(roomA, roomBConnected));
            Assert.IsFalse(PlayerMovementValidator.AreCellsDirectlyConnected(roomA, lockedVaultDisconnected));
            Assert.IsFalse(PlayerMovementValidator.AreCellsDirectlyConnected(roomA, outdoorCell));

            var foyerWithExit = new ACE.Server.Physics.Common.EnvCell
            {
                ID = 0xC6A90100,
                Portals = new List<ACE.DatLoader.Entity.CellPortal> { MakePortal(ushort.MaxValue) }
            };
            var arwicOutdoor = new ACE.Server.Physics.Common.LandCell { ID = 0xC6A90022 };
            Assert.IsTrue(PlayerMovementValidator.AreCellsDirectlyConnected(foyerWithExit, arwicOutdoor));
            Assert.IsTrue(PlayerMovementValidator.AreCellsDirectlyConnected(arwicOutdoor, foyerWithExit));
        }

        [TestMethod]
        public void RedTeam_ReverseMeleeChargeEscapeAndNonChargeMoveToSpeedAbuseAreBlocked()
        {
            ConfigManager.Config.Server.WorldRuleset = Ruleset.CustomDM;
            var player = CreateLocomotionTestPlayer(470, HoldKey.Run, MotionCommand.WalkForward, out var cell);
            var startPos = new Position(cell.ID, 0f, 0f, 0.005f, 0f, 0f, 0f, 1f);
            player.MovementValidator.OnServerPositionSet(player, startPos, 100.0);

            var targetBehind = new PhysicsObj
            {
                ID = 0x80007777,
                CurCell = cell,
                Scale = 1.0f,
                Position = new ACE.Server.Physics.Common.Position
                {
                    ObjCellID = cell.ID,
                    Frame = new AFrame(new Vector3(0f, -10f, 0.005f), Quaternion.Identity)
                },
                PartArray = new PartArray
                {
                    Setup = new ACE.Server.Physics.Setup
                    {
                        NumCylsphere = 1,
                        CylSphere = new List<CylSphere> { new CylSphere(Vector3.Zero, 1.6f, 0.5f) }
                    }
                }
            };

            ACE.Server.Physics.Managers.ServerObjectManager.AddServerObject(targetBehind);
            try
            {
                var moveTo = new MoveToManager(player.PhysicsObj, player.PhysicsObj.WeenieObj)
                {
                    Initialized = true,
                    SoughtObjectID = targetBehind.ID
                };
                moveTo.MovementParams.CanCharge = true;
                moveTo.MovementParams.Speed = 1.5f;
                player.PhysicsObj.MovementManager.MoveToManager = moveTo;
                player.IsMoving = true;

                var normalRunSpeed = (float)MovementSystem.GetRunRate(0f, 470, 1.5f) * 4.0f;
                var chargeStepDist = normalRunSpeed * 1.38f;

                // 1. Triggering ChargeTo on a target at Y=-10 while fleeing NORTH to Y=+10.8 via AutonomousPosition must NOT get 1.5x charge speed.
                var fleeOk = true;
                var fleeY = 0f;
                for (var step = 1; step <= 4; step++)
                {
                    fleeY += chargeStepDist;
                    var fleePos = new Position(cell.ID, 0f, fleeY, 0.005f, 0f, 0f, 0f, 1f);
                    if (!player.MovementValidator.CheckHorizontalBudget(player, fleePos, 100.0 + step, clientContact: true, out _, out _, out _, out var debt, out _))
                    {
                        fleeOk = false;
                        break;
                    }
                    player.MovementValidator.CommitAcceptedMove(player, fleePos, 100.0 + step, debt, SupportKind.Walkable, clientContact: true);
                }
                Assert.IsFalse(fleeOk, "Fleeing away from a melee charge target must not receive the 1.5x charge multiplier.");

                // 2. Charging TOWARD the target at Y=-10 at 1.38x run speed passes cleanly.
                player.MovementValidator.OnServerPositionSet(player, startPos, 200.0);
                var chargeTowardPos = new Position(cell.ID, 0f, -8.8f, 0.005f, 0f, 0f, 1f, 0f);
                Assert.IsTrue(player.MovementValidator.CheckHorizontalBudget(
                    player, chargeTowardPos, 200.85, clientContact: true, out _, out _, out _, out _, out var towardReason), towardReason);

                // 3. Clicking a non-charge object (door/corpse MoveToObject, CanCharge=false, Speed=1.0) must not grant 1.5x speed even toward the object.
                targetBehind.Position.Frame.Origin = new Vector3(0f, -45f, 0.005f);
                moveTo.MovementParams.CanCharge = false;
                moveTo.MovementParams.Speed = 1.0f;
                player.MovementValidator.OnServerPositionSet(player, startPos, 300.0);
                var doorAbuseOk = true;
                var abuseY = 0f;
                for (var step = 1; step <= 4; step++)
                {
                    abuseY -= chargeStepDist;
                    var abusePos = new Position(cell.ID, 0f, abuseY, 0.005f, 0f, 0f, 1f, 0f);
                    if (!player.MovementValidator.CheckHorizontalBudget(player, abusePos, 300.0 + step, clientContact: true, out _, out _, out _, out var debt, out _))
                    {
                        doorAbuseOk = false;
                        break;
                    }
                    player.MovementValidator.CommitAcceptedMove(player, abusePos, 300.0 + step, debt, SupportKind.Walkable, clientContact: true);
                }
                Assert.IsFalse(doorAbuseOk, "Non-charge MoveToObject (clicking a door/corpse) must not grant 1.5x charge speed.");
            }
            finally
            {
                ACE.Server.Physics.Managers.ServerObjectManager.RemoveServerObject(targetBehind);
            }
        }

        [TestMethod]
        public void RedTeam_FullSpeedBackpedalKitingBlockedWhileBackpedalBackStrafeAndJumpSpinPass()
        {
            ConfigManager.Config.Server.WorldRuleset = Ruleset.CustomDM;
            var player = CreateLocomotionTestPlayer(470, HoldKey.Run, MotionCommand.WalkForward, out var cell);
            var forwardSpeed = (float)MovementSystem.GetRunRate(0f, 470, 1.5f) * 4.0f;
            var backpedalSpeed = forwardSpeed * MotionInterp.BackwardsFactor;

            // 1. Spoofing ForwardCommand=WalkForward while facing +Y (Quaternion.Identity) and kiting backwards (-Y) at 100% forward sprint speed is caught.
            var startPos = new Position(cell.ID, 0f, 50f, 0.005f, 0f, 0f, 0f, 1f);
            player.MovementValidator.OnServerPositionSet(player, startPos, 100.0);
            var fullSpeedBackKiteCaught = false;
            var y = 50f;
            for (var step = 1; step <= 5; step++)
            {
                y -= forwardSpeed;
                var kitePos = new Position(cell.ID, 0f, y, 0.005f, 0f, 0f, 0f, 1f);
                if (!player.MovementValidator.CheckHorizontalBudget(player, kitePos, 100.0 + step, clientContact: true, out _, out _, out _, out var debt, out _))
                {
                    fullSpeedBackKiteCaught = true;
                    break;
                }
                player.MovementValidator.CommitAcceptedMove(player, kitePos, 100.0 + step, debt, SupportKind.Walkable, clientContact: true);
            }
            Assert.IsTrue(fullSpeedBackKiteCaught, "Grounded backwards kiting at 100% forward sprint speed while facing +Y must be blocked.");

            // 2. Legitimate retail 0.65x backpedaling and S+C diagonal back-strafing pass cleanly.
            player.MovementValidator.OnServerPositionSet(player, startPos, 200.0);
            player.PhysicsObj.get_minterp().RawState.ForwardCommand = (uint)MotionCommand.WalkBackwards;
            y = 50f;
            for (var step = 1; step <= 10; step++)
            {
                y -= backpedalSpeed;
                var legitBackPos = new Position(cell.ID, 0f, y, 0.005f, 0f, 0f, 0f, 1f);
                Assert.IsTrue(player.MovementValidator.CheckHorizontalBudget(
                    player, legitBackPos, 200.0 + step, clientContact: true, out _, out _, out _, out var debt, out var r), r);
                player.MovementValidator.CommitAcceptedMove(player, legitBackPos, 200.0 + step, debt, SupportKind.Walkable, clientContact: true);
            }

            player.PhysicsObj.get_minterp().RawState.SideStepCommand = (uint)MotionCommand.SideStepRight;
            var sideSpeed = Math.Min(MotionInterp.SidestepAnimSpeed * MotionInterp.MaxSidestepAnimRate, MotionInterp.WalkAnimSpeed * MotionInterp.SidestepFactor * (float)MovementSystem.GetRunRate(0f, 470, 1.5f));
            var backStrafePos = new Position(cell.ID, sideSpeed, y - backpedalSpeed, 0.005f, 0f, 0f, 0f, 1f);
            Assert.IsTrue(player.MovementValidator.CheckHorizontalBudget(
                player, backStrafePos, 211.0, clientContact: true, out _, out _, out _, out _, out var bsReason), bsReason);

            // 3. Mid-air 180-degree PvP jump-spin casting preserves 100% forward ballistic horizontal speed while facing backwards in the air.
            player.PhysicsObj.get_minterp().RawState.ForwardCommand = (uint)MotionCommand.WalkForward;
            player.PhysicsObj.get_minterp().RawState.SideStepCommand = (uint)MotionCommand.Invalid;
            player.MovementValidator.OnServerPositionSet(player, startPos, 300.0);
            var jump = new ACE.Server.Network.Structure.JumpPack
            {
                Extent = 1.0f,
                Velocity = new Vector3(0f, forwardSpeed, 6.0f),
                Position = startPos
            };
            Assert.IsTrue(player.MovementValidator.ValidateAndClampJump(player, jump, 300.0, out _));
            var spun180Pos = new Position(cell.ID, 0f, 50f + forwardSpeed, 0.005f, 0f, 0f, 1f, 0f);
            Assert.IsTrue(player.MovementValidator.CheckHorizontalBudget(
                player, spun180Pos, 301.0, clientContact: false, out _, out _, out _, out _, out var spinReason), spinReason);
        }

        [TestMethod]
        public void RedTeam_UnwalkableSteepCliffMicroStepClimbingBlockedWhileVNotchWedgeAndDownhillSlidePass()
        {
            var player = CreateLocomotionTestPlayer(470, HoldKey.Run, MotionCommand.WalkForward, out var cell);
            var basePos = new Position(cell.ID, 20f, 20f, 10.0f, 0f, 0f, 0f, 1f);
            player.MovementValidator.OnServerPositionSet(player, basePos, 100.0);

            // Step 1 onto an unwalkable steep slope (+0.60m <= stepUpHeight + LedgeAirMargin = 0.95m) sets fixed airborneMaxZ = 10.95m.
            var slopeStep1 = new Position(cell.ID, 20f, 20.5f, 10.60f, 0f, 0f, 0f, 1f);
            Assert.IsTrue(player.MovementValidator.CheckVerticalAndSupport(
                player, slopeStep1, 101.0, SupportKind.SteepSlope, out var r1), r1);
            player.MovementValidator.CommitAcceptedMove(player, slopeStep1, 101.0, 0.0, SupportKind.SteepSlope, clientContact: true);

            // Step 2 trying to micro-step another +0.60m up the unwalkable cliff (z=11.20 > 10.95m ceiling) is rejected!
            var slopeClimb2 = new Position(cell.ID, 20f, 21.0f, 11.20f, 0f, 0f, 0f, 1f);
            Assert.IsFalse(player.MovementValidator.CheckVerticalAndSupport(
                player, slopeClimb2, 102.0, SupportKind.SteepSlope, out var climbReason));
            StringAssert.Contains(climbReason, "unwalkable slope climb");

            // Resting wedged in a mountain V-notch at z=10.60m and sliding downhill to z=4.00m both pass without false rollback.
            Assert.IsTrue(player.MovementValidator.CheckVerticalAndSupport(
                player, slopeStep1, 105.0, SupportKind.SteepSlope, out var wedgeReason), wedgeReason);
            var downhillSlide = new Position(cell.ID, 20f, 26.0f, 4.00f, 0f, 0f, 0f, 1f);
            Assert.IsTrue(player.MovementValidator.CheckVerticalAndSupport(
                player, downhillSlide, 106.0, SupportKind.SteepSlope, out var slideReason), slideReason);
        }

        [TestMethod]
        public void ComputeMaxGroundSpeed_CoversOverburdenedWalkDiagonalStrafeAndCharge()
        {
            // Overburdened character (runRate 0.35 -> run speed 1.40 m/s) holding Shift to walk moves at 3.12 forward + 1.56 sidestep (~3.49 m/s).
            var overburdenedMax = PlayerMovementValidator.ComputeMaxGroundSpeed(0.35f, isCharging: false, scale: 1.0f);
            Assert.IsTrue(overburdenedMax >= 3.48f, $"Expected >= 3.48 m/s for overburdened walk, got {overburdenedMax}");

            // Diagonal strafe-run at runRate 1.5: sqrt((4*1.5)^2 + (1.56*1.5)^2) = sqrt(36 + 5.4756) = 6.440 m/s.
            var diagonalMax = PlayerMovementValidator.ComputeMaxGroundSpeed(1.5f, isCharging: false, scale: 1.0f);
            Assert.AreEqual(6.440155f, diagonalMax, 1e-3f);

            // Melee ChargeTo applies 1.5x to forward run speed.
            var chargeMax = PlayerMovementValidator.ComputeMaxGroundSpeed(1.5f, isCharging: true, scale: 1.0f);
            Assert.IsTrue(chargeMax > 9.2f);
        }

        [TestMethod]
        public void UpdateEffectiveRunRate_HoldsPeakDuringGraceAfterRoadOrSprintDrop()
        {
            var validator = new PlayerMovementValidator();

            Assert.AreEqual(2.2f, validator.UpdateEffectiveRunRate(2.2f, 100.0), 1e-5f);
            Assert.AreEqual(2.2f, validator.UpdateEffectiveRunRate(1.5f, 101.0), 1e-5f);
            Assert.AreEqual(2.2f, validator.UpdateEffectiveRunRate(1.5f, 101.9), 1e-5f);
            Assert.AreEqual(1.5f, validator.UpdateEffectiveRunRate(1.5f, 103.1), 1e-5f);
        }

        [TestMethod]
        public void SetHoldKey_RestoresRunHoldKey()
        {
            var minterp = new MotionInterp
            {
                RawState = new RawMotionState()
            };
            minterp.RawState.CurrentHoldKey = HoldKey.Run;

            minterp.SetHoldKey(HoldKey.None, false);
            Assert.AreEqual(HoldKey.None, minterp.RawState.CurrentHoldKey);

            minterp.SetHoldKey(HoldKey.Run, false);
            Assert.AreEqual(HoldKey.Run, minterp.RawState.CurrentHoldKey);
        }

        [TestMethod]
        public void GetRunRate_ExhaustedAtSkill800DropsToZeroSkill()
        {
            var player = CreateStubPlayerWithRunSkill(800, stamina: 100);
            Assert.IsNotNull(player.MovementValidator);

            var fullStaminaRate = player.GetRunRate();
            Assert.AreEqual(4.5f, fullStaminaRate, 1e-4f);

            player.Stamina.Current = 0;
            var exhaustedRate = player.GetRunRate();
            Assert.IsTrue(exhaustedRate < 1.1f, $"Exhausted Run 800 rate must drop to runSkill=0 rate, got {exhaustedRate}");
        }

        [TestMethod]
        public void EnqueueSample_CoalescesSameCellOverflowAndPreservesBroadcastFlag()
        {
            var validator = new PlayerMovementValidator();

            for (var i = 0; i < PlayerMovementValidator.MaxQueuedSamples + 4; i++)
            {
                var pos = new Position(0xA9B40019, 10 + i, 20, 0, 0, 0, 0, 1);
                var broadcast = i == PlayerMovementValidator.MaxQueuedSamples - 1;
                validator.EnqueueSample(pos, 100.0 + i * 0.05, broadcast, true);
            }

            Assert.IsTrue(validator.HasPendingSamples);
            validator.ClearQueue();
            Assert.IsFalse(validator.HasPendingSamples);
        }

        [TestMethod]
        public void CheckVerticalAndSupport_DetectsStationaryMidAirHover()
        {
            var player = CreateStubPlayerWithRunSkill(300, stamina: 100);
            var groundPos = new Position(0x019E0131, 30.3f, -41.0f, 0.10f, 0f, 0f, 0f, 1f);
            player.MovementValidator.OnServerPositionSet(player, groundPos, 100.0);

            var airPos = new Position(0x019E0131, 30.3f, -41.0f, 0.55f, 0f, 0f, 0f, 1f);
            Assert.IsTrue(player.MovementValidator.CheckVerticalAndSupport(player, airPos, 100.2, SupportKind.None, out _));
            player.MovementValidator.CommitAcceptedMove(player, airPos, 100.2, 0.0, SupportKind.None);

            // Stationary hover at identical airPos past AirHoverGraceSeconds must be rejected.
            Assert.IsFalse(player.MovementValidator.CheckVerticalAndSupport(player, airPos, 102.1, SupportKind.None, out var reason));
            StringAssert.Contains(reason, "hover");
        }

        [TestMethod]
        public void CheckVerticalAndSupport_RejectsGroundContactClaimedInOpenAir()
        {
            var player = CreateStubPlayerWithRunSkill(300, stamina: 100);
            var groundPos = new Position(0x019E0131, 30.3f, -41.0f, 0.10f, 0f, 0f, 0f, 1f);
            player.MovementValidator.OnServerPositionSet(player, groundPos, 100.0);

            var airPos = new Position(0x019E0131, 30.3f, -41.0f, 0.30f, 0f, 0f, 0f, 1f);
            Assert.IsTrue(player.MovementValidator.CheckVerticalAndSupport(player, airPos, 100.1, SupportKind.None, out _, clientContact: true));
            Assert.IsTrue(player.MovementValidator.CheckVerticalAndSupport(player, airPos, 100.2, SupportKind.None, out _, clientContact: true));
            Assert.IsFalse(player.MovementValidator.CheckVerticalAndSupport(player, airPos, 100.4, SupportKind.None, out var reason, clientContact: true));
            StringAssert.Contains(reason, "ground contact claimed");

            // an honest fall reports no contact, and a sample without the claim restarts the timer
            player.MovementValidator.OnServerPositionSet(player, groundPos, 110.0);
            Assert.IsTrue(player.MovementValidator.CheckVerticalAndSupport(player, airPos, 110.05, SupportKind.None, out _, clientContact: true));
            Assert.IsTrue(player.MovementValidator.CheckVerticalAndSupport(player, airPos, 110.15, SupportKind.None, out _, clientContact: false));
            Assert.IsTrue(player.MovementValidator.CheckVerticalAndSupport(player, airPos, 110.2, SupportKind.None, out _, clientContact: true));
            Assert.IsTrue(player.MovementValidator.CheckVerticalAndSupport(player, airPos, 110.3, SupportKind.None, out _, clientContact: true));

            // a sample that claims no contact must not start the timer: the first claim (a stale one at a jump's landing) gets the full grace
            player.MovementValidator.OnServerPositionSet(player, groundPos, 120.0);
            Assert.IsTrue(player.MovementValidator.CheckVerticalAndSupport(player, airPos, 120.05, SupportKind.None, out _, clientContact: false));
            Assert.IsTrue(player.MovementValidator.CheckVerticalAndSupport(player, airPos, 120.3, SupportKind.None, out _, clientContact: true));
        }

        [TestMethod]
        public void CommitAcceptedMove_PreservesActiveJumpDuringInitialTakeoffMoveToState()
        {
            var player = CreateStubPlayerWithRunSkill(470, stamina: 500);
            var floorPos = new Position(0x019E0106, -0.248f, -29.426f, 0.005f, 0f, 0f, 0f, 1f);
            player.MovementValidator.OnServerPositionSet(player, floorPos, 100.0);

            // Simulate takeoff jump followed 2ms later by MoveToState at z=0.203 (still within SupportProbeDepth of floor, !clientContact)
            var validatorType = typeof(PlayerMovementValidator);
            validatorType.GetProperty(nameof(PlayerMovementValidator.Air)).SetValue(player.MovementValidator, AirState.Jumping);
            validatorType.GetProperty(nameof(PlayerMovementValidator.AirStartTime)).SetValue(player.MovementValidator, 100.0);
            validatorType.GetProperty(nameof(PlayerMovementValidator.JumpVz)).SetValue(player.MovementValidator, 4.11f);
            validatorType.GetProperty(nameof(PlayerMovementValidator.AirCeilingZ)).SetValue(player.MovementValidator, 1.87f);

            var takeoffMoveToStatePos = new Position(0x019E0106, -0.235f, -29.048f, 0.203f, 0f, 0f, 0f, 1f);
            player.MovementValidator.CommitAcceptedMove(player, takeoffMoveToStatePos, 100.002, 0.0, SupportKind.Walkable, clientContact: false);
            Assert.IsTrue(player.MovementValidator.HasActiveJump, "Takeoff MoveToState within SupportProbeDepth must not cancel HasActiveJump.");

            var apexTurnPos = new Position(0x019E0106, -0.115f, -25.462f, 0.969f, 0f, 0f, 0f, 1f);
            Assert.IsTrue(player.MovementValidator.CheckVerticalAndSupport(player, apexTurnPos, 100.455, SupportKind.None, out var err), err);
        }

        [TestMethod]
        public void JumpPack_Unpacks56BytePayloadWithTakeoffPositionAndSequences()
        {
            using var ms = new MemoryStream();
            using (var writer = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true))
            {
                writer.Write(0.85f);
                writer.Write(-0.14f);
                writer.Write(3.12f);
                writer.Write(5.69f);
                writer.Write(0xA7B40029u);
                writer.Write(131.300f);
                writer.Write(2.257f);
                writer.Write(28.005f);
                writer.Write(-0.999741f);
                writer.Write(0.0f);
                writer.Write(0.0f);
                writer.Write(-0.022756f);
                writer.Write((ushort)0x00C2);
                writer.Write((ushort)0x0012);
                writer.Write((ushort)0x0003);
                writer.Write((ushort)0x0005);
            }

            Assert.AreEqual(56L, ms.Length);
            ms.Position = 0;

            using var reader = new BinaryReader(ms);
            var jump = new ACE.Server.Network.Structure.JumpPack(reader);

            Assert.AreEqual(56L, ms.Position);
            Assert.AreEqual(0.85f, jump.Extent, 1e-5f);
            Assert.AreEqual(5.69f, jump.Velocity.Z, 1e-5f);
            Assert.AreEqual(0xA7B40029u, jump.Position.Cell);
            Assert.AreEqual(131.300f, jump.Position.PositionX, 1e-3f);
            Assert.AreEqual(28.005f, jump.Position.PositionZ, 1e-3f);
            Assert.AreEqual((ushort)0x00C2, jump.InstanceSequence);
            Assert.AreEqual((ushort)0x0012, jump.ServerControlSequence);
            Assert.AreEqual((ushort)0x0003, jump.TeleportSequence);
            Assert.AreEqual((ushort)0x0005, jump.ForcePositionSequence);
        }

        [TestMethod]
        public void FindObjCollisions_IgnoreCreatures_DoesNotDeflectSpherePathOnCylSphere()
        {
            var mover = new PhysicsObj();
            var monster = new PhysicsObj
            {
                State = PhysicsState.ReportCollisions | PhysicsState.Gravity | PhysicsState.Missile,
                Scale = 1.0f,
                Position = new ACE.Server.Physics.Common.Position
                {
                    ObjCellID = 0x019E0110,
                    Frame = new AFrame(new Vector3(13.705f, -30.217f, 0.003f), Quaternion.Identity)
                },
                PartArray = new PartArray
                {
                    Setup = new ACE.Server.Physics.Setup
                    {
                        NumCylsphere = 1,
                        CylSphere = new List<CylSphere>
                        {
                            new CylSphere(Vector3.Zero, 1.6f, 0.6f)
                        }
                    }
                }
            };

            var startPos = new ACE.Server.Physics.Common.Position
            {
                ObjCellID = 0x019E0110,
                Frame = new AFrame(new Vector3(13.399f, -29.738f, 0.005f), Quaternion.Identity)
            };
            var targetPos = new ACE.Server.Physics.Common.Position
            {
                ObjCellID = 0x019E0110,
                Frame = new AFrame(new Vector3(13.658f, -29.847f, 0.005f), Quaternion.Identity)
            };

            var trans = Transition.MakeTransition();
            try
            {
                trans.InitObject(mover, ObjectInfoState.Contact | ObjectInfoState.OnWalkable | ObjectInfoState.IgnoreCreatures);
                trans.ObjectInfo.StepUpHeight = 0.6f;
                trans.InitSphere(2, new List<ACE.Server.Physics.Sphere>
                {
                    new ACE.Server.Physics.Sphere(new Vector3(0, 0, 0.45f), 0.45f),
                    new ACE.Server.Physics.Sphere(new Vector3(0, 0, 1.35f), 0.45f)
                }, 1.0f);
                trans.InitPath(null, startPos, targetPos);
                trans.SpherePath.SetCheckPos(targetPos, null);
                trans.SpherePath.CacheGlobalSphere(Vector3.Zero);
                trans.SpherePath.CacheGlobalCurrCenter();

                var state = monster.FindObjCollisions(trans);
                Assert.AreEqual(TransitionState.OK, state);
                Assert.AreEqual(targetPos.Frame.Origin.X, trans.SpherePath.CheckPos.Frame.Origin.X, 1e-4f);
                Assert.AreEqual(targetPos.Frame.Origin.Y, trans.SpherePath.CheckPos.Frame.Origin.Y, 1e-4f);
                Assert.AreEqual(targetPos.Frame.Origin.Z, trans.SpherePath.CheckPos.Frame.Origin.Z, 1e-4f);
            }
            finally
            {
                Transition.Release(trans);
            }
        }

        [TestMethod]
        public void RawMotionState_OmittedCurrentHoldKeyDefaultsToHoldKeyNone()
        {
            using var ms = new MemoryStream();
            using (var writer = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true))
            {
                // Flags = ForwardCommand (0x4) only; CurrentHoldKey (0x1) omitted as retail does when walking
                writer.Write((uint)ACE.Server.Network.Enum.RawMotionFlags.ForwardCommand);
                writer.Write((uint)MotionCommand.WalkForward);
                writer.Write(0x019E0114u);
                writer.Write(10.0f);
                writer.Write(-20.0f);
                writer.Write(0.005f);
                writer.Write(1.0f);
                writer.Write(0.0f);
                writer.Write(0.0f);
                writer.Write(0.0f);
                writer.Write((ushort)1);
                writer.Write((ushort)1);
                writer.Write((ushort)0);
                writer.Write((ushort)0);
                writer.Write((byte)1);
                writer.Write((byte)0);
                writer.Write((byte)0);
                writer.Write((byte)0);
            }

            ms.Position = 0;
            using var reader = new BinaryReader(ms);
            var moveToState = new ACE.Server.Network.Structure.MoveToState(null, reader);
            Assert.AreEqual(HoldKey.None, moveToState.RawMotionState.CurrentHoldKey);

            var animRaw = new RawMotionState();
            animRaw.CurrentHoldKey = HoldKey.Run;
            animRaw.SetState(moveToState.RawMotionState);
            Assert.AreEqual(HoldKey.None, animRaw.CurrentHoldKey);
        }

        [TestMethod]
        public void ComputeExpectedLocalGroundVelocity_HandlesForwardBackwardPureStrafeAndDiagonal()
        {
            var raw = new RawMotionState
            {
                CurrentStyle = (uint)MotionCommand.NonCombat,
                ForwardCommand = (uint)MotionCommand.WalkForward,
                ForwardSpeed = 1.0f
            };

            var fwdWalk = RunWalkInference.ComputeExpectedLocalGroundVelocity(StubMotionTableId, raw, 2.0f, 1.0f, HoldKey.None);
            var fwdRun = RunWalkInference.ComputeExpectedLocalGroundVelocity(StubMotionTableId, raw, 2.0f, 1.0f, HoldKey.Run);
            Assert.AreEqual(0.0f, fwdWalk.X, 1e-4f);
            Assert.AreEqual(2.602f, fwdWalk.Y, 1e-3f);
            Assert.AreEqual(8.000f, fwdRun.Y, 1e-3f);

            raw.ForwardCommand = (uint)MotionCommand.WalkBackwards;
            var backWalk = RunWalkInference.ComputeExpectedLocalGroundVelocity(StubMotionTableId, raw, 2.0f, 1.0f, HoldKey.None);
            var backRun = RunWalkInference.ComputeExpectedLocalGroundVelocity(StubMotionTableId, raw, 2.0f, 1.0f, HoldKey.Run);
            Assert.AreEqual(-2.602f * MotionInterp.BackwardsFactor, backWalk.Y, 1e-3f);
            Assert.AreEqual(-2.602f * MotionInterp.BackwardsFactor * 2.0f, backRun.Y, 1e-3f);

            raw.ForwardCommand = (uint)MotionCommand.Ready;
            raw.SideStepCommand = (uint)MotionCommand.SideStepRight;
            raw.SideStepSpeed = 1.0f;
            var strafeWalk = RunWalkInference.ComputeExpectedLocalGroundVelocity(StubMotionTableId, raw, 3.0f, 1.0f, HoldKey.None);
            var strafeRunCapped = RunWalkInference.ComputeExpectedLocalGroundVelocity(StubMotionTableId, raw, 3.0f, 1.0f, HoldKey.Run);
            Assert.AreEqual(1.56f, strafeWalk.X, 1e-2f);
            Assert.AreEqual(3.75f, strafeRunCapped.X, 1e-2f);

            raw.ForwardCommand = (uint)MotionCommand.WalkForward;
            raw.SideStepCommand = (uint)MotionCommand.SideStepLeft;
            var diagWalk = RunWalkInference.ComputeExpectedLocalGroundVelocity(StubMotionTableId, raw, 2.0f, 1.0f, HoldKey.None);
            var diagRun = RunWalkInference.ComputeExpectedLocalGroundVelocity(StubMotionTableId, raw, 2.0f, 1.0f, HoldKey.Run);
            Assert.AreEqual(-1.56f, diagWalk.X, 1e-2f);
            Assert.AreEqual(2.602f, diagWalk.Y, 1e-3f);
            Assert.AreEqual(-3.12f, diagRun.X, 1e-2f);
            Assert.AreEqual(8.000f, diagRun.Y, 1e-3f);
        }

        [TestMethod]
        public void Jump_WithEnforcementOff_DoesNotLeaveAirState()
        {
            ConfigManager.Config.Server.WorldRuleset = Ruleset.EoR;
            var player = CreateLocomotionTestPlayer(470, HoldKey.Run, MotionCommand.WalkForward, out var cell);
            var startPos = new Position(cell.ID, 10f, 10f, 0.005f, 0f, 0f, 0f, 1f);
            player.MovementValidator.OnServerPositionSet(player, startPos, 100.0);

            PropertyManager.ModifyBool("enforce_player_movement", false);
            try
            {
                var jump = new ACE.Server.Network.Structure.JumpPack { Extent = 1.0f, Velocity = new Vector3(0f, 5f, 8f), Position = startPos };
                Assert.IsTrue(player.MovementValidator.ValidateAndClampJump(player, jump, 100.5, out _));
                Assert.IsFalse(player.MovementValidator.IsAirborne, "nothing validates the landing, so the jump must not leave the validator airborne");
            }
            finally
            {
                PropertyManager.ModifyBool("enforce_player_movement", true);
            }
        }

        [TestMethod]
        public void RunWalkInference_IsGatedOffOnCustomDMRuleset()
        {
            ConfigManager.Config.Server.WorldRuleset = Ruleset.CustomDM;
            var player = CreateLocomotionTestPlayer(470, HoldKey.Run, MotionCommand.WalkForward, out var cell);
            player.MovementValidator.OnMoveToState(100.0);
            Assert.IsNull(player.MovementValidator.RunWalk, "CustomDM uses the patched client 0xF61C packet and must skip server-side Shift inference.");
            Assert.IsTrue(player.CheckIsRunning());
        }

        [TestMethod]
        public void RunWalkInference_DetectsShiftWalkAndShiftRunIncludingSmoothMouselookArcAndUphillSlope()
        {
            ConfigManager.Config.Server.WorldRuleset = Ruleset.EoR;
            try
            {
                var player = CreateLocomotionTestPlayer(470, HoldKey.Run, MotionCommand.WalkForward, out var cell);
                var runRate = player.GetRunRate();
                var startPos = new Position(cell.ID, 0.0f, 0.0f, 0.005f, 0f, 0f, 0f, 1f);

                // Pressing W from rest sends a 0-distance MoveToState (isAutonomousPosition: false) that seeds the anchor.
                player.MovementValidator.OnMoveToState(100.0);
                player.MovementValidator.RunWalk.ProcessStationarySample(player, startPos, 100.0, clientContact: true, isAutonomousPosition: false);
                Assert.IsTrue(player.CheckIsRunning());

                // Player immediately holds Shift and walks uphill (+2.2m Z on a ~40 deg slope, 2.602m horizontal) -> toggles Run -> Walk on the first 1.0s AutoPos!
                var walkSpeed = 2.602f;
                var uphillWalkPos = new Position(cell.ID, 0.0f, walkSpeed, 2.205f, 0f, 0f, 0f, 1f);
                var toggledToWalk = player.MovementValidator.RunWalk.ProcessAcceptedSample(
                    player, cell, uphillWalkPos, 101.0, clientContact: true, SupportKind.Walkable, isAutonomousPosition: true);
                Assert.IsTrue(toggledToWalk, "First 1.0s walking AutoPos after pressing W + Shift must toggle to walk despite uphill Z delta.");
                Assert.IsFalse(player.CheckIsRunning());
                Assert.AreEqual(MotionCommand.WalkForward, player.CurrentMovementData.Invalid.State.ForwardCommand);

                // Player continues walking while smoothly mouselook-turning 90 deg East (omega = pi/2 rad/s -> dx = 2v/pi, dy = 2v/pi).
                var arcDelta = 2.0f * walkSpeed / MathF.PI;
                var qEast = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, -MathF.PI * 0.5f);
                var arcWalkPos = new Position(cell.ID, arcDelta, walkSpeed + arcDelta, 2.205f, qEast.X, qEast.Y, qEast.Z, qEast.W);
                var falseToggleOnTurn = player.MovementValidator.RunWalk.ProcessAcceptedSample(
                    player, cell, arcWalkPos, 102.0, clientContact: true, SupportKind.Walkable, isAutonomousPosition: true);
                Assert.IsFalse(falseToggleOnTurn, "Smooth 90-degree mouselook arc while walking must not cause a false toggle.");
                Assert.IsFalse(player.CheckIsRunning());

                // Player releases Shift while facing East (+X) and runs for 1.0s -> toggles Walk -> Run on the next AutoPos!
                var runSpeed = 4.000f * runRate;
                var eastRunPos = new Position(cell.ID, arcDelta + runSpeed, walkSpeed + arcDelta, 2.205f, qEast.X, qEast.Y, qEast.Z, qEast.W);
                var toggledToRun = player.MovementValidator.RunWalk.ProcessAcceptedSample(
                    player, cell, eastRunPos, 103.0, clientContact: true, SupportKind.Walkable, isAutonomousPosition: true);
                Assert.IsTrue(toggledToRun, "Releasing Shift must toggle back to run on the next 1.0s AutoPos.");
                Assert.IsTrue(player.CheckIsRunning());
                Assert.AreEqual(MotionCommand.RunForward, player.CurrentMovementData.Invalid.State.ForwardCommand);
            }
            finally
            {
                ConfigManager.Config.Server.WorldRuleset = Ruleset.CustomDM;
            }
        }

        [TestMethod]
        public void RunWalkInference_DoesNotFalseToggleToWalkOnWallSlideObstacleBlockOrRunRateGrace()
        {
            ConfigManager.Config.Server.WorldRuleset = Ruleset.EoR;
            try
            {
                var player = CreateLocomotionTestPlayer(470, HoldKey.Run, MotionCommand.WalkForward, out var cell);
                var anchor = new Position(cell.ID, 10.0f, 10.0f, 0.005f, 0f, 0f, 0f, 1f);
                player.MovementValidator.OnMoveToState(200.0);
                player.MovementValidator.RunWalk.ProcessStationarySample(player, anchor, 200.0, clientContact: true, isAutonomousPosition: false);

                // 1. Running into an angled wall at ~72 deg so sideways wall-slide scalar speed equals 2.52 m/s (dx=2.40, dy=0.78)
                var wallSlidePos = new Position(cell.ID, 12.40f, 10.78f, 0.005f, 0f, 0f, 0f, 1f);
                Assert.IsFalse(player.MovementValidator.RunWalk.ProcessAcceptedSample(
                    player, cell, wallSlidePos, 201.0, clientContact: true, SupportKind.Walkable, isAutonomousPosition: true));
                Assert.IsTrue(player.CheckIsRunning(), "72-degree wall slide at 2.52 m/s scalar speed must not toggle to walk.");

                // 2. Stalled nearly stationary against a perpendicular wall (0.40 m in 1.0 s)
                var stalledPos = new Position(cell.ID, 12.40f, 11.18f, 0.005f, 0f, 0f, 0f, 1f);
                Assert.IsFalse(player.MovementValidator.RunWalk.ProcessAcceptedSample(
                    player, cell, stalledPos, 202.0, clientContact: true, SupportKind.Walkable, isAutonomousPosition: true));
                Assert.IsTrue(player.CheckIsRunning(), "Stalling against a wall must not toggle to walk.");

                // 3. Running 2.52 m straight into a blocking live monster standing 0.55 m ahead of newPosition
                var blockedByMonsterPos = new Position(cell.ID, 12.40f, 13.70f, 0.005f, 0f, 0f, 0f, 1f);
                var blockingMonster = new PhysicsObj
                {
                    ID = 0x80005555,
                    State = PhysicsState.ReportCollisions | PhysicsState.Gravity,
                    Scale = 1.0f,
                    CurCell = cell,
                    Position = new ACE.Server.Physics.Common.Position
                    {
                        ObjCellID = cell.ID,
                        Frame = new AFrame(new Vector3(12.40f, 14.30f, 0.005f), Quaternion.Identity)
                    },
                    PartArray = new PartArray
                    {
                        Setup = new ACE.Server.Physics.Setup
                        {
                            NumCylsphere = 1,
                            CylSphere = new List<CylSphere>
                            {
                                new CylSphere(Vector3.Zero, 1.6f, 0.50f)
                            }
                        }
                    }
                };
                var shadow = new ACE.Server.Physics.Common.ShadowObj(blockingMonster, cell);
                cell.AddShadowObject(shadow);
                try
                {
                    Assert.IsFalse(player.MovementValidator.RunWalk.ProcessAcceptedSample(
                        player, cell, blockedByMonsterPos, 203.0, clientContact: true, SupportKind.Walkable, isAutonomousPosition: true));
                    Assert.IsTrue(player.CheckIsRunning(), "Stopping against a blocking creature after 2.52m of run must not toggle to walk.");
                }
                finally
                {
                    cell.ShadowObjectList.Remove(shadow);
                }

                // 4. Unobstructed 2.52 m step during RunRateGraceSeconds after a run-rate change
                player.MovementValidator.RunWalk.OnRunRateChanged(203.5);
                var gracePos = new Position(cell.ID, 12.40f, 16.22f, 0.005f, 0f, 0f, 0f, 1f);
                Assert.IsFalse(player.MovementValidator.RunWalk.ProcessAcceptedSample(
                    player, cell, gracePos, 204.0, clientContact: true, SupportKind.Walkable, isAutonomousPosition: true));
                Assert.IsTrue(player.CheckIsRunning(), "Run-rate grace window must suppress Run -> Walk false toggles.");
            }
            finally
            {
                ConfigManager.Config.Server.WorldRuleset = Ruleset.CustomDM;
            }
        }

        private static Player CreateLocomotionTestPlayer(ushort runRanks, HoldKey initialHoldKey, MotionCommand forwardCmd, out ACE.Server.Physics.Common.ObjCell cell)
        {
            var player = CreateStubPlayerWithRunSkill(runRanks, stamina: 500);
            cell = new ACE.Server.Physics.Common.EnvCell
            {
                ID = 0x019E0114,
                CellStructure = new ACE.Server.Physics.Common.CellStruct(),
                Portals = new List<ACE.DatLoader.Entity.CellPortal>(),
                StaticObjects = new List<PhysicsObj>()
            };

            var minterp = new MotionInterp
            {
                RawState = new RawMotionState
                {
                    CurrentHoldKey = initialHoldKey,
                    CurrentStyle = (uint)MotionCommand.NonCombat,
                    ForwardCommand = (uint)forwardCmd,
                    ForwardSpeed = 1.0f
                },
                InterpretedState = new InterpretedMotionState
                {
                    CurrentStyle = (uint)MotionCommand.NonCombat,
                    ForwardCommand = initialHoldKey == HoldKey.Run ? (uint)MotionCommand.RunForward : (uint)MotionCommand.WalkForward,
                    ForwardSpeed = 1.0f
                },
                PendingMotions = new LinkedList<MotionNode>()
            };

            var physObj = new PhysicsObj
            {
                ID = 0x5000000F,
                Scale = 1.0f,
                State = PhysicsState.ReportCollisions | PhysicsState.Gravity | PhysicsState.EdgeSlide | PhysicsState.PathClipped,
                TransientState = TransientStateFlags.Contact | TransientStateFlags.OnWalkable,
                CurCell = cell,
                Position = new ACE.Server.Physics.Common.Position
                {
                    ObjCellID = cell.ID,
                    Frame = new AFrame(Vector3.Zero, Quaternion.Identity)
                },
                MovementManager = new MovementManager
                {
                    MotionInterpreter = minterp
                },
                PartArray = new PartArray
                {
                    Sequence = new Sequence(),
                    Setup = new ACE.Server.Physics.Setup
                    {
                        NumSphere = 1,
                        Sphere = new List<ACE.Server.Physics.Sphere>
                        {
                            new ACE.Server.Physics.Sphere(new Vector3(0, 0, 0.45f), 0.45f)
                        }
                    }
                }
            };
            typeof(SetupModel).GetProperty(nameof(SetupModel.StepUpHeight)).SetValue(physObj.PartArray.Setup._dat, 0.6f);
            typeof(SetupModel).GetProperty(nameof(SetupModel.StepDownHeight)).SetValue(physObj.PartArray.Setup._dat, 0.6f);
            minterp.PhysicsObj = physObj;
            minterp.WeenieObj = new ACE.Server.Physics.Common.WeenieObject(player);
            physObj.set_weenie_obj(minterp.WeenieObj);
            PhysicsObjBackingField.SetValue(player, physObj);

            var netRaw = new ACE.Server.Network.Structure.RawMotionState
            {
                Flags = ACE.Server.Network.Enum.RawMotionFlags.ForwardCommand |
                        (initialHoldKey == HoldKey.Run ? ACE.Server.Network.Enum.RawMotionFlags.CurrentHoldKey : 0),
                CurrentHoldKey = initialHoldKey,
                CurrentStyle = MotionStance.NonCombat,
                ForwardCommand = forwardCmd,
                ForwardSpeed = 1.0f
            };
            player.CurrentMoveToState = new ACE.Server.Network.Structure.MoveToState
            {
                WorldObject = player,
                RawMotionState = netRaw
            };
            player.CurrentMotionState = new ACE.Server.Entity.Motion(MotionStance.NonCombat, initialHoldKey == HoldKey.Run ? MotionCommand.RunForward : MotionCommand.WalkForward);
            return player;
        }

        private static Player CreateStubPlayerWithRunSkill(ushort runRanks, uint stamina, ushort jumpRanks = 460)
        {
            var player = (Player)RuntimeHelpers.GetUninitializedObject(typeof(Player));
            var biota = new Biota
            {
                PropertiesFloat = new Dictionary<PropertyFloat, double>(),
                PropertiesInt = new Dictionary<PropertyInt, int>(),
                PropertiesDID = new Dictionary<PropertyDataId, uint> { [PropertyDataId.MotionTable] = StubMotionTableId },
                PropertiesAttribute = new Dictionary<PropertyAttribute, PropertiesAttribute>
                {
                    [PropertyAttribute.Strength] = new PropertiesAttribute
                    {
                        InitLevel = 100
                    },
                    [PropertyAttribute.Endurance] = new PropertiesAttribute
                    {
                        InitLevel = 100
                    },
                    [PropertyAttribute.Coordination] = new PropertiesAttribute
                    {
                        InitLevel = 100
                    },
                    [PropertyAttribute.Quickness] = new PropertiesAttribute
                    {
                        InitLevel = 100
                    },
                },
                PropertiesAttribute2nd = new Dictionary<PropertyAttribute2nd, PropertiesAttribute2nd>
                {
                    [PropertyAttribute2nd.MaxHealth] = new PropertiesAttribute2nd
                    {
                        InitLevel = 100,
                        CurrentLevel = 100
                    },
                    [PropertyAttribute2nd.MaxStamina] = new PropertiesAttribute2nd
                    {
                        InitLevel = 200,
                        CurrentLevel = stamina
                    },
                },
                PropertiesSkill = new Dictionary<Skill, PropertiesSkill>
                {
                    [Skill.Run] = new PropertiesSkill
                    {
                        SAC = SkillAdvancementClass.Trained,
                        InitLevel = 0,
                        LevelFromPP = (ushort)(runRanks - 67),
                    },
                    [Skill.Jump] = new PropertiesSkill
                    {
                        SAC = SkillAdvancementClass.Trained,
                        InitLevel = 0,
                        LevelFromPP = (ushort)(jumpRanks - 100),
                    },
                },
                PropertiesEnchantmentRegistry = new Collection<PropertiesEnchantmentRegistry>(),
            };

            BiotaBackingField.SetValue(player, biota);
            BiotaLockField.SetValue(player, new ReaderWriterLockSlim());
            SequencesBackingField.SetValue(player, new SequenceManager());
            EquippedObjectsField.SetValue(player, new Dictionary<ObjectGuid, WorldObject>());
            player.EnchantmentManager = new EnchantmentManagerWithCaching(player);

            var attrs = new Dictionary<PropertyAttribute, CreatureAttribute>
            {
                [PropertyAttribute.Strength] = new CreatureAttribute(player, PropertyAttribute.Strength),
                [PropertyAttribute.Endurance] = new CreatureAttribute(player, PropertyAttribute.Endurance),
                [PropertyAttribute.Coordination] = new CreatureAttribute(player, PropertyAttribute.Coordination),
                [PropertyAttribute.Quickness] = new CreatureAttribute(player, PropertyAttribute.Quickness),
            };
            AttributesBackingField.SetValue(player, attrs);

            var vitals = new Dictionary<PropertyAttribute2nd, CreatureVital>
            {
                [PropertyAttribute2nd.MaxHealth] = new CreatureVital(player, PropertyAttribute2nd.MaxHealth),
                [PropertyAttribute2nd.MaxStamina] = new CreatureVital(player, PropertyAttribute2nd.MaxStamina),
            };
            VitalsBackingField.SetValue(player, vitals);
            player.Health.Current = 100;
            player.Stamina.Current = stamina;

            var skills = new Dictionary<Skill, CreatureSkill>
            {
                [Skill.Run] = new CreatureSkill(player, Skill.Run, biota.PropertiesSkill[Skill.Run]),
                [Skill.Jump] = new CreatureSkill(player, Skill.Jump, biota.PropertiesSkill[Skill.Jump]),
            };
            SkillsBackingField.SetValue(player, skills);

            return player;
        }
    }
}
