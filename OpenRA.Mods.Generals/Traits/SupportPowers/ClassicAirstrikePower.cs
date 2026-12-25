#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more
 * information, see COPYING.
 */
#endregion

using System.Collections.Generic;
using System.Linq;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Common;
using OpenRA.Mods.Common.Activities;
using OpenRA.Mods.Common.Effects;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;
using OpenRA.Mods.Cameo.Activities;
using OpenRA.Mods.Cameo.Traits;
using OpenRA.Mods.Cameo.Warheads;
using OpenRA.Mods.Generals.Activities;
using OpenRA.Mods.Generals.Traits;
using OpenRA.Mods.Generals.Warheads;

namespace OpenRA.Mods.Generals.Traits
{
	public class ClassicAirstrikeSquadMember
	{
		[Desc("Where this aircraft spawns, relative to the formation's entry point.")]
		public readonly WVec SpawnOffset = WVec.Zero;

		[Desc("Where this aircraft aims, relative to the ordered target.")]
		public readonly WVec TargetOffset = WVec.Zero;

		public string ActorType;
	}

	[Desc("Airstrike support power that places every aircraft in the formation individually, ",
		"instead of spreading a uniform SquadOffset the way AirstrikePower does. Used by the ",
		"Generals and ShockWave support powers, which hand-place their planes.")]
	public class ClassicAirstrikePowerInfo : DirectionalSupportPowerInfo
	{
		[FieldLoader.LoadUsing(nameof(LoadSquad))]
		[Desc("One entry per aircraft. The key is the actor type; repeat it with an @tag ",
			"(usa_f16@1, usa_f16@2, ...) to field several of the same aircraft, because ",
			"MiniYaml cannot hold a duplicate key in one node.")]
		public readonly ClassicAirstrikeSquadMember[] Squad = [];

		[Desc("How many attack runs the formation makes over the target.")]
		public readonly int Strikes = 1;

		[Desc("Number of possible facings the formation can arrive from.")]
		public readonly int QuantizedFacings = 32;

		[Desc("How long, in ticks, each aircraft circles the target on its first run before it flies off (Zero Hour's Spectre Gunship `OrbitTime`).",
			"0, the default, keeps the plain fly-over, so a power that does not set this behaves exactly as before.")]
		public readonly int OrbitTicks = 0;

		[Desc("Radius of the circle flown while orbiting.")]
		public readonly WDist OrbitRadius = WDist.FromCells(3);

		[Desc("Additional distance from the map edge to spawn the aircraft.")]
		public readonly WDist Cordon = new(5120);

		[ActorReference]
		[Desc("Actor to spawn when the aircraft start attacking.")]
		public readonly string CameraActor = null;

		[Desc("Amount of time to keep the camera alive after the aircraft have finished.")]
		public readonly int CameraRemoveDelay = 25;

		[Desc("Weapon range offset to apply during the beacon clock calculation.")]
		public readonly WDist BeaconDistanceOffset = WDist.FromCells(6);

		static object LoadSquad(MiniYaml yaml)
		{
			var node = yaml.NodeWithKeyOrDefault("Squad");
			if (node == null)
				return System.Array.Empty<ClassicAirstrikeSquadMember>();

			var members = new List<ClassicAirstrikeSquadMember>();
			foreach (var entry in node.Value.Nodes)
			{
				var member = FieldLoader.Load<ClassicAirstrikeSquadMember>(entry.Value);

				// `usa_f16@2` means "another usa_f16"; the tag only exists to keep the
				// MiniYaml keys unique inside one node.
				var at = entry.Key.IndexOf('@');
				member.ActorType = at < 0 ? entry.Key : entry.Key[..at];
				members.Add(member);
			}

			return members.ToArray();
		}

		public override object Create(ActorInitializer init) { return new ClassicAirstrikePower(init.Self, this); }
	}

	public class ClassicAirstrikePower : DirectionalSupportPower
	{
		readonly ClassicAirstrikePowerInfo info;

		public ClassicAirstrikePower(Actor self, ClassicAirstrikePowerInfo info)
			: base(self, info)
		{
			this.info = info;
		}

		public override void Activate(Actor self, Order order, SupportPowerManager manager)
		{
			base.Activate(self, order, manager);

			var facing = info.UseDirectionalTarget && order.ExtraData != uint.MaxValue
				? (WAngle?)WAngle.FromFacing((int)order.ExtraData)
				: null;

			SendAirstrike(self, order.Target.CenterPosition, facing);
		}

		public Actor[] SendAirstrike(Actor self, WPos target, WAngle? facing = null)
		{
			var level = GetLevel();
			if (level == 0 || info.Squad.Length == 0)
				return [];

			var startPos = target;
			if (!facing.HasValue)
			{
				if (self.OccupiesSpace != null)
				{
					startPos = self.World.Map.CenterOfCell(self.World.Map.ChooseClosestEdgeCell(self.Location));
					facing = new WVec((target - startPos).X, (target - startPos).Y, 0).Yaw;
				}
				else
					facing = new WAngle(1024 * self.World.SharedRandom.Next(info.QuantizedFacings) / info.QuantizedFacings);
			}

			// Every plane in the formation flies at the lead plane's altitude, so the
			// hand-placed offsets stay in one plane rather than fanning out vertically.
			var leadType = info.Squad[0].ActorType;
			var altitude = self.World.Map.Rules.Actors[leadType].TraitInfo<AircraftInfo>().CruiseAltitude.Length;

			var attackRotation = WRot.FromYaw(facing.Value);
			var delta = new WVec(0, -1024, 0).Rotate(attackRotation);
			startPos += new WVec(0, 0, altitude);
			target += new WVec(0, 0, altitude);
			var startEdge = startPos - (self.World.Map.DistanceToEdge(startPos, -delta) + info.Cordon).Length * delta / 1024;
			var finishEdge = target + (self.World.Map.DistanceToEdge(target, delta) + info.Cordon).Length * delta / 1024;

			Actor camera = null;
			Beacon beacon = null;
			var aircraftInRange = new Dictionary<Actor, bool>();

			void OnEnterRange(Actor a)
			{
				if (info.CameraActor != null && camera == null && !aircraftInRange.Any(kv => kv.Value))
				{
					self.World.AddFrameEndTask(w =>
					{
						camera = w.CreateActor(info.CameraActor,
						[
							new LocationInit(self.World.Map.CellContaining(target)),
							new OwnerInit(self.Owner),
						]);
					});
				}

				RemoveBeacon(beacon);
				aircraftInRange[a] = true;
			}

			void OnExitRange(Actor a)
			{
				aircraftInRange[a] = false;
				if (!aircraftInRange.Any(kv => kv.Value))
					RemoveCamera(camera);
			}

			void OnRemovedFromWorld(Actor a)
			{
				aircraftInRange[a] = false;
				if (aircraftInRange.All(kv => !kv.Key.IsInWorld))
				{
					RemoveCamera(camera);
					RemoveBeacon(beacon);
				}
			}

			var aircraft = new List<Actor>();
			var spawnOffsets = new List<WVec>();

			foreach (var member in info.Squad)
			{
				// Includes the 90 degree rotation between body and world coordinates.
				var spawnOffset = member.SpawnOffset.Rotate(attackRotation);
				var targetOffset = member.TargetOffset.Rotate(attackRotation);

				var a = self.World.CreateActor(false, member.ActorType,
				[
					new CenterPositionInit(startEdge + spawnOffset),
					new OwnerInit(self.Owner),
					new FacingInit(facing.Value),
				]);

				aircraft.Add(a);
				spawnOffsets.Add(spawnOffset);
				aircraftInRange.Add(a, false);

				// A squad member carries EITHER AttackBomber or CA's AttackBomberCA, and
				// the two do not share a base class, so both have to be wired here.
				// Missing the CA one is not a degraded flight path, it is a crash: both
				// traits read `target.CenterPosition` unconditionally on every tick
				// (AttackBomberCA.cs:57), and an unset Target throws
				// InvalidOperationException, "Attempting to query the position of an
				// invalid Target". `usa_spectregunship` and `usa_f16` declare the CA
				// trait, so the Spectre gunship strike and the F-16 strike killed the
				// game a few ticks after they fired.
				var attack = a.TraitOrDefault<AttackBomber>();
				if (attack != null)
				{
					attack.SetTarget(target + targetOffset);
					attack.OnEnteredAttackRange += OnEnterRange;
					attack.OnExitedAttackRange += OnExitRange;
					attack.OnRemovedFromWorld += OnRemovedFromWorld;
				}
				else
				{
					var attackCA = a.TraitOrDefault<AttackBomberCA>();
					if (attackCA != null)
					{
						attackCA.SetTarget(self.World, target + targetOffset);
						attackCA.OnEnteredAttackRange += OnEnterRange;
						attackCA.OnExitedAttackRange += OnExitRange;
						attackCA.OnRemovedFromWorld += OnRemovedFromWorld;
					}
				}
			}

			self.World.AddFrameEndTask(w =>
			{
				PlayLaunchSounds();

				Actor distanceTestActor = null;
				for (var i = 0; i < aircraft.Count; i++)
				{
					var a = aircraft[i];
					var spawnOffset = spawnOffsets[i];
					w.Add(a);

					// One pass per strike: in over the target, out to the far edge, and
					// back round to the entry point if another run is due.
					for (var strike = 0; strike < info.Strikes; strike++)
					{
						a.QueueActivity(new Fly(a, Target.FromPos(target + spawnOffset)));

						// Orbit: after the first arrival, circle the target for OrbitTicks (see OrbitPlan).
						// Skipped when OrbitTicks is 0, which is every power that does not ask for it.
						if (strike == 0 && info.OrbitTicks > 0)
						{
							a.QueueActivity(new OrbitActivity(target + spawnOffset, info.OrbitRadius.Length, info.OrbitTicks));
						}

						a.QueueActivity(new Fly(a, Target.FromPos(finishEdge + spawnOffset)));
						if (strike < info.Strikes - 1)
							a.QueueActivity(new Fly(a, Target.FromPos(startEdge + spawnOffset)));
					}

					a.QueueActivity(new RemoveSelf());
					distanceTestActor = a;
				}

				if (Info.DisplayBeacon)
				{
					var distance = (target - startEdge).HorizontalLength;

					beacon = new Beacon(
						self.Owner,
						target - new WVec(0, 0, altitude),
						Info.BeaconPaletteIsPlayerPalette,
						Info.BeaconPalette,
						Info.BeaconImage,
						Info.BeaconPosters.First(bp => bp.Key == level).Value,
						Info.BeaconPosterPalette,
						Info.BeaconSequence,
						Info.ArrowSequence,
						Info.CircleSequence,
						Info.ClockSequence,
						() => 1 - ((distanceTestActor.CenterPosition - target).HorizontalLength - info.BeaconDistanceOffset.Length) * 1f / distance,
						Info.BeaconDelay);

					w.Add(beacon);
				}
			});

			return aircraft.ToArray();
		}

		void RemoveCamera(Actor camera)
		{
			if (camera == null)
				return;

			camera.QueueActivity(new Wait(info.CameraRemoveDelay));
			camera.QueueActivity(new RemoveSelf());
		}

		void RemoveBeacon(Beacon beacon)
		{
			if (beacon == null)
				return;

			Self.World.AddFrameEndTask(w => w.Remove(beacon));
		}
	}
}
