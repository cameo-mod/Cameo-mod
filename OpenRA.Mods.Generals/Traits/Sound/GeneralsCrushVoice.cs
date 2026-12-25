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
using OpenRA.Mods.Common.Traits;
using OpenRA.Support;
using OpenRA.Traits;

namespace OpenRA.Mods.Generals.Traits
{
	// Zero Hour plays VoiceCrush instead of the move line when a
	// force-move is aimed at a target the unit can crush (CommandXlat.cpp 440-443). Mobile answers every Move, Scatter and Stop order first, because MobileInfo has no
	// Requires and so is built before a trait added by yaml (ActorInfo.TraitsInConstructOrder), and VoiceExts.PlayVoiceForOrder takes the first IOrderVoice whose phrase plays
	// a clip. The rules give the actor's Mobile a Voice whose key in its voice set has no clips (the voice sets already
	// have empty keys, for example Action in audio/generals.yaml), so Mobile's phrase plays nothing and the next IOrderVoice, this one, is asked. It answers what Mobile
	// answered, with MoveVoice (the Voice Mobile had), except a Move whose target cell holds an actor this unit crushes, which gets CrushVoice.
	[Desc("Plays the Zero Hour Crush voice line for a force-move onto a crushable actor, and MoveVoice (the Mobile voice it replaces) for every other Move, Scatter and Stop order.")]
	public class GeneralsCrushVoiceInfo : TraitInfo, IObservesVariablesInfo
	{
		[VoiceReference]
		[Desc("Voice phrase for a Move order aimed at a cell that holds an actor this unit can crush.")]
		public readonly string CrushVoice = null;

		[VoiceReference]
		[Desc("The phrase Mobile answered Move, Scatter and Stop orders with before the rules gave it a silent key.")]
		public readonly string MoveVoice = null;

		[VoiceReference]
		[Desc("Voice phrase for a Move order while UpgradedCondition holds. Zero Hour CommandXlat.cpp 455-468: an infantry dozer-harvester (the GLA Worker) with Upgrade_GLAWorkerShoes plays VoiceMoveUpgraded for a move.")]
		public readonly string UpgradedVoice = null;

		[ConsumedConditionReference]
		[Desc("Boolean expression for the upgrade (the worker shoes condition). UpgradedVoice is used for Move only while it is true.")]
		public readonly BooleanExpression UpgradedCondition = null;

		public override object Create(ActorInitializer init) { return new GeneralsCrushVoice(this); }
	}

	public class GeneralsCrushVoice : INotifyCreated, IOrderVoice, IObservesVariables
	{
		readonly GeneralsCrushVoiceInfo info;
		Mobile mobile;
		bool upgraded;

		public GeneralsCrushVoice(GeneralsCrushVoiceInfo info)
		{
			this.info = info;
		}

		void INotifyCreated.Created(Actor self)
		{
			mobile = self.TraitOrDefault<Mobile>();
		}

		IEnumerable<VariableObserver> IObservesVariables.GetVariableObservers()
		{
			if (info.UpgradedCondition != null)
				yield return new VariableObserver(UpgradedConditionChanged, info.UpgradedCondition.Variables);
		}

		void UpgradedConditionChanged(Actor self, IReadOnlyDictionary<string, int> conditions)
		{
			upgraded = info.UpgradedCondition.Evaluate(conditions);
		}

		bool CrushesSomethingAt(Actor self, in Target target)
		{
			var crushes = mobile.Info.LocomotorInfo.Crushes;
			if (crushes.IsEmpty)
				return false;

			var cell = self.World.Map.CellContaining(target.CenterPosition);
			foreach (var other in self.World.ActorMap.GetActorsAt(cell))
			{
				if (other == self || other.IsDead)
					continue;

				foreach (var c in other.TraitsImplementing<ICrushable>())
					if (c.CrushableBy(other, self, crushes))
						return true;
			}

			return false;
		}

		// The phrase for a Move order, with no engine object in it. A phrase the actor's voice set lacks would throw in Sound.PlayPredefined, so one that has(phrase) denies is never
		// returned: the crush phrase falls back to the move phrase, and null makes the next IOrderVoice answer.
		public static string ChooseMovePhrase(bool crushesSomething, string crush, string move, System.Func<string, bool> has)
		{
			if (crushesSomething && crush != null && has(crush))
				return crush;

			return move != null && has(move) ? move : null;
		}

		string IOrderVoice.VoicePhraseForOrder(Actor self, Order order)
		{
			if (mobile == null || mobile.IsTraitDisabled || info.MoveVoice == null)
				return null;

			switch (order.OrderString)
			{
				case "Move":
					// the same shroud test Mobile.VoicePhraseForOrder makes (Mobile.cs 1001-1009)
					if (!mobile.Info.LocomotorInfo.MoveIntoShroud && order.Target.Type != TargetType.Invalid)
					{
						var cell = self.World.Map.CellContaining(order.Target.CenterPosition);
						if (!self.Owner.Shroud.IsExplored(cell))
							return null;
					}

					if (info.CrushVoice != null && order.Target.Type != TargetType.Invalid && CrushesSomethingAt(self, order.Target))
					{
						var phrase = ChooseMovePhrase(true, info.CrushVoice, info.MoveVoice, self.HasVoice);
						if (phrase == info.CrushVoice)
							Log.Write("debug", "GeneralsCrushVoice: " + self.Info.Name + " Crush " + info.CrushVoice + " tick " + self.World.WorldTick);

						return phrase;
					}

					if (upgraded && info.UpgradedVoice != null && self.HasVoice(info.UpgradedVoice))
					{
						Log.Write("debug", "GeneralsCrushVoice: " + self.Info.Name + " MoveUpgraded " + info.UpgradedVoice + " tick " + self.World.WorldTick);
						return info.UpgradedVoice;
					}

					return ChooseMovePhrase(false, info.CrushVoice, info.MoveVoice, self.HasVoice);
				case "Scatter":
				case "Stop":
					return ChooseMovePhrase(false, info.CrushVoice, info.MoveVoice, self.HasVoice);
				default:
					return null;
			}
		}
	}
}
