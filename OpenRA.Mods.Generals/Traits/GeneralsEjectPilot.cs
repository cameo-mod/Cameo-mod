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

using OpenRA.Mods.Common;
using OpenRA.Mods.Common.Activities;
using OpenRA.Mods.Common.Traits;
using OpenRA.Primitives;
using OpenRA.Traits;

namespace OpenRA.Mods.Generals.Traits
{
	[Desc("Stock Zero Hour EjectPilotDie (GameLogic/Object/Die/EjectPilotDie.cpp; Zero Hour INI: 48 modules on the USA aircraft, Humvee, Tomahawk, Crusader, Paladin, Avenger and Microwave objects and their General copies).",
		"On death the pilot is created for the same owner: parachuting in the air (AirCreationList OCL_EjectPilotViaParachute) and on the ground (OCL_EjectPilotOnGround), once, at the dying actor.",
		"Stock conditions: VeterancyLevels = ALL -REGULAR (use RequiresCondition 'rank-veteran == N', one instance per rank, each with the matching pilot), DeathTypes = ALL -CRUSHED -SPLATTED (ExcludedDamageTypes), ExemptStatus = HIJACKED (ExemptWhenOwnerChanged: a vehicle taken by a hijacker has no pilot).",
		"No success roll (stock has none): every qualifying death ejects. The Voice (stock VoiceEject, EjectPilotDie.cpp 91) plays only when the pilot is created, at the dying actor.")]
	public class GeneralsEjectPilotInfo : ConditionalTraitInfo
	{
		[ActorReference]
		[Desc("Pilot to create. It needs the Parachutable trait.")]
		public readonly string PilotActor = "usa_pilot";

		[VoiceReference]
		[Desc("Voice phrase played at the dying actor when the pilot is created (null: none; the voice tool of Sound sets Eject once the voice set has the rows, because the engine lint rejects a phrase the voice set lacks).")]
		public readonly string Voice = null;

		[Desc("Do the voices play under shroud or fog.")]
		public readonly bool AudibleThroughFog = false;

		[Desc("Damage types of a death that never ejects (stock CRUSHED and SPLATTED).")]
		public readonly BitSet<DamageType> ExcludedDamageTypes = default;

		[Desc("Eject while the actor is airborne (stock AirCreationList).")]
		public readonly bool EjectInAir = true;

		[Desc("Eject on the ground (stock GroundCreationList).")]
		public readonly bool EjectOnGround = true;

		[Desc("An actor that has changed owner (hijacked, stock ExemptStatus HIJACKED) does not eject.")]
		public readonly bool ExemptWhenOwnerChanged = true;

		[Desc("Create the pilot even where it cannot stand (it may get stuck).")]
		public readonly bool AllowUnsuitableCell = false;

		[Desc("Sound at the death position when a pilot parachutes out.")]
		public readonly string ChuteSound = null;

		public override object Create(ActorInitializer init) { return new GeneralsEjectPilot(this); }
	}

	public class GeneralsEjectPilot : ConditionalTrait<GeneralsEjectPilotInfo>, INotifyKilled, INotifyOwnerChanged
	{
		bool ownerChanged;

		public GeneralsEjectPilot(GeneralsEjectPilotInfo info)
			: base(info) { }

		void INotifyOwnerChanged.OnOwnerChanged(Actor self, Player oldOwner, Player newOwner)
		{
			ownerChanged = true;
		}

		void INotifyKilled.Killed(Actor self, AttackInfo e)
		{
			if (IsTraitDisabled || self.Owner.WinState == WinState.Lost || self.World.Disposing || !self.World.Map.Contains(self.Location))
				return;

			if (Info.ExemptWhenOwnerChanged && ownerChanged)
				return;

			if (!Info.ExcludedDamageTypes.IsEmpty && e.Damage.DamageTypes.Overlaps(Info.ExcludedDamageTypes))
				return;

			var cp = self.CenterPosition;
			var inAir = !self.IsAtGroundLevel();
			if ((inAir && !Info.EjectInAir) || (!inAir && !Info.EjectOnGround))
				return;

			var pilotName = Info.PilotActor.ToLowerInvariant();
			if (!self.World.Map.Rules.Actors.TryGetValue(pilotName, out var pilotInfo))
				return;

			// the dying actor still stands in its own cell inside Killed(), and CanEnterCell with a null entering actor returns false for any cell that is not free before it reads ignoreActor (Locomotor.CanMoveFreelyInto), so a ground death would always be refused: BlockedByActor.None keeps the terrain test and drops the actor test
			if (!Info.AllowUnsuitableCell && !pilotInfo.TraitInfo<IPositionableInfo>().CanEnterCell(self.World, null, self.Location, SubCell.FullCell, self, BlockedByActor.None))
				return;

			// the voice is played at the dying actor, once, only when the pilot is created (stock EjectPilotDie.cpp 91)
			var pos = cp;
			if (Info.Voice != null && (Info.AudibleThroughFog || (!self.World.ShroudObscures(pos) && !self.World.FogObscures(pos))))
				self.PlayVoiceLocal(Info.Voice, 1f);

			var owner = self.Owner;
			var location = self.Location;
			self.World.AddFrameEndTask(w =>
			{
				var td = new TypeDictionary
				{
					new OwnerInit(owner),
					new LocationInit(location),
				};

				var spawnPos = cp;
				if (inAir)
				{
					var subCell = w.ActorMap.FreeSubCell(location);
					if (subCell != SubCell.Invalid)
					{
						td.Add(new SubCellInit(subCell));
						spawnPos = w.Map.CenterOfSubCell(location, subCell) + new WVec(0, 0, cp.Z);
					}
				}

				td.Add(new CenterPositionInit(spawnPos));

				var pilot = w.CreateActor(true, pilotName, td);

				if (!inAir)
					pilot.QueueActivity(false, new Nudge(pilot));
				else if (Info.ChuteSound != null)
					Game.Sound.Play(SoundType.World, Info.ChuteSound, cp);
			});
		}
	}
}
