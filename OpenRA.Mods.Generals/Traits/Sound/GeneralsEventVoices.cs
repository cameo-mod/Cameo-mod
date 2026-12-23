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

using System;
using System.Collections.Generic;
using System.Linq;
using OpenRA.Mods.Common.Activities;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.Generals.Traits
{
	// Zero Hour voice slots that no engine or Cameo trait plays, kept in one
	// trait. Each option is independent and does nothing while its voice field is null. Every voice named here must exist in the
	// actor's voice set: a missing phrase throws in Sound.PlayPredefined (Sound.cs 529-531), so the set key and the trait go together in the rules.
	//   Eject         EjectPilotDie.cpp 91: the pilot ejects as the aircraft or vehicle dies. EjectOnDeath (engine) gives no event, so Killed queues a frame-end task inside a
	//                 frame-end task (after every task the Killed notifications queued, EjectOnDeath's included) and looks for a PilotActor of the owner in the dead actor's cell that
	//                 was not there at Killed. The voice plays at that position, to the owner, with the pilot as the voiced actor (the dead actor may be disposed by then).
	//   LowFuel       JetAIUpdate.cpp 363: a jet circling above its airfield for a free slot. Engine ReturnToBase.cs 102-108 queues FlyIdle when no airfield is free; the activity
	//                 chain ReturnToBase > FlyIdle is walked through the public ChildActivity (Activity.cs 56), once every LowFuelInterval ticks (Aircraft.cs 165: 150).
	//   Fear          ActiveBody.cpp 650-660, YELLOW_DAMAGE_PERCENT 0.25 (ActiveBody.cpp 70): health falls from above 25 percent to below it, 25 percent chance. Damaged runs after
	//                 the damage is applied, so the health before is HP plus the damage dealt.
	//   TaskComplete  SpecialAbilityUpdate.cpp 767-783 for the abilities with no line of their own (Hacker disable building, Rebel booby trap). Ours has no finish event for them,
	//                 so the voice plays on the first shot of a listed weapon at a target and not again at that target until the actor goes idle (INotifyBecomingIdle): once per
	//                 order, not once per shot.
	[Desc("Plays the Zero Hour Eject, LowFuel, Fear and TaskComplete voice lines for a Generals actor.")]
	public class GeneralsEventVoicesInfo : TraitInfo
	{
		[VoiceReference]
		[Desc("Voice phrase played when the pilot ejects as the actor dies. Needs PilotActor.")]
		public readonly string EjectVoice = null;

		[ActorReference]
		[Desc("The pilot actor EjectOnDeath creates for this actor.")]
		public readonly string PilotActor = null;

		[VoiceReference]
		[Desc("Voice phrase played while the aircraft circles above a busy airfield.")]
		public readonly string LowFuelVoice = null;

		[Desc("Ticks between two LowFuel phrases.")]
		public readonly int LowFuelInterval = 150;

		[VoiceReference]
		[Desc("Voice phrase played when health falls below FearHealthPercent.")]
		public readonly string FearVoice = null;

		[Desc("Health percent the Fear phrase waits for (retail YELLOW_DAMAGE_PERCENT is 25).")]
		public readonly int FearHealthPercent = 25;

		[Desc("Chance in percent that the Fear phrase plays (retail 25).")]
		public readonly int FearChance = 25;

		[VoiceReference]
		[Desc("Voice phrase played on the first shot of a TaskCompleteWeapons weapon at a target, once per order.")]
		public readonly string TaskCompleteVoice = null;

		[Desc("Weapon names (lower case or not) whose first shot at a target plays TaskCompleteVoice.")]
		public readonly HashSet<string> TaskCompleteWeapons = new();

		public override object Create(ActorInitializer init) { return new GeneralsEventVoices(this); }
	}

	public class GeneralsEventVoices : INotifyCreated, INotifyKilled, INotifyDamage, INotifyAttack, INotifyBecomingIdle, ITick
	{
		readonly GeneralsEventVoicesInfo info;
		readonly HashSet<string> taskWeapons;
		IHealth health;
		string voiceSet;
		int fuelCooldown;
		Actor taskTarget;

		public GeneralsEventVoices(GeneralsEventVoicesInfo info)
		{
			this.info = info;
			taskWeapons = new HashSet<string>(info.TaskCompleteWeapons.Select(x => x.ToLowerInvariant()));
		}

		// One debug line per phrase, before the owner test, so a test game shows the trigger in debug.log.
		static void Say(World w, string actor, string option, string phrase)
		{
			Log.Write("debug", "GeneralsEventVoices: " + actor + " " + option + " " + phrase + " tick " + w.WorldTick);
		}

		static bool OwnerHears(Actor self)
		{
			var local = self.World.LocalPlayer ?? self.World.RenderPlayer;
			return local != null && self.Owner == local;
		}

		void INotifyCreated.Created(Actor self)
		{
			health = self.TraitOrDefault<IHealth>();
			voiceSet = self.TraitsImplementing<IVoiced>().Select(v => v.VoiceSet).FirstOrDefault(s => !string.IsNullOrEmpty(s));
		}

		void INotifyKilled.Killed(Actor self, AttackInfo e)
		{
			if (info.EjectVoice == null || string.IsNullOrEmpty(info.PilotActor) || voiceSet == null || self.World.Disposing)
				return;

			var world = self.World;
			var cell = self.Location;
			var owner = self.Owner;
			var pos = self.CenterPosition;
			var set = voiceSet.ToLowerInvariant();
			var phrase = info.EjectVoice;
			var pilotName = info.PilotActor;
			var faction = owner.Faction.InternalName;
			var before = new HashSet<uint>(world.ActorMap.GetActorsAt(cell)
				.Where(a => string.Equals(a.Info.Name, pilotName, StringComparison.OrdinalIgnoreCase)).Select(a => a.ActorID));

			world.AddFrameEndTask(w1 => w1.AddFrameEndTask(w2 =>
			{
				var pilot = w2.ActorMap.GetActorsAt(cell).FirstOrDefault(a => a.Owner == owner && !before.Contains(a.ActorID)
					&& string.Equals(a.Info.Name, pilotName, StringComparison.OrdinalIgnoreCase));
				if (pilot == null)
					return;

				Say(w2, pilot.Info.Name, "Eject", phrase);
				var local = w2.LocalPlayer ?? w2.RenderPlayer;
				if (local == null || owner != local)
					return;

				Game.Sound.PlayPredefined(SoundType.World, w2.Map.Rules, null, pilot, set, phrase, faction, false, pos, 1f, true);
			}));
		}

		void ITick.Tick(Actor self)
		{
			if (info.LowFuelVoice == null)
				return;

			if (fuelCooldown > 0)
			{
				fuelCooldown--;
				return;
			}

			fuelCooldown = 5;
			var inReturn = false;
			for (var a = self.CurrentActivity; a != null; a = a.ChildActivity)
			{
				if (a is ReturnToBase)
					inReturn = true;
				else if (inReturn && a is FlyIdle)
				{
					fuelCooldown = info.LowFuelInterval;
					Say(self.World, self.Info.Name, "LowFuel", info.LowFuelVoice);
					if (OwnerHears(self))
						self.PlayVoice(info.LowFuelVoice);

					return;
				}
			}
		}

		void INotifyDamage.Damaged(Actor self, AttackInfo e)
		{
			if (info.FearVoice == null || health == null || e.Damage.Value <= 0)
				return;

			var max = health.MaxHP;
			var hp = health.HP;
			var limit = max * (long)info.FearHealthPercent;
			if (hp <= 0 || hp * 100L >= limit || (hp + e.Damage.Value) * 100L <= limit)
				return;

			if (self.World.LocalRandom.Next(0, 100) >= info.FearChance)
				return;

			Say(self.World, self.Info.Name, "Fear", info.FearVoice);
			if (OwnerHears(self))
				self.PlayVoice(info.FearVoice);
		}

		void INotifyAttack.Attacking(Actor self, in Target target, Armament a, Barrel barrel)
		{
			if (info.TaskCompleteVoice == null || taskWeapons.Count == 0 || target.Type != TargetType.Actor)
				return;

			if (!taskWeapons.Contains(a.Info.Weapon.ToLowerInvariant()) || taskTarget == target.Actor)
				return;

			taskTarget = target.Actor;
			Say(self.World, self.Info.Name, "TaskComplete", info.TaskCompleteVoice);
			if (OwnerHears(self))
				self.PlayVoice(info.TaskCompleteVoice);
		}

		void INotifyAttack.PreparingAttack(Actor self, in Target target, Armament a, Barrel barrel) { }

		void INotifyBecomingIdle.OnBecomingIdle(Actor self)
		{
			taskTarget = null;
		}
	}
}
