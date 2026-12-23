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
using System.Collections.Immutable;
using OpenRA.Mods.Common.Traits;
using OpenRA.Support;
using OpenRA.Traits;

namespace OpenRA.Mods.Generals.Traits
{
	// Zero Hour plays
	// BuildingDisabled (gpowerdn) when a structure or vehicle goes from not disabled to disabled by low power, EMP, subdual or a
	// hack, and BuildingEnabled (gpowerup) when the last of those ends, timed ones included (Object.cpp 2085-2115, 2252-2273,
	// 2341-2355; MiscAudio.ini 20-23; SoundEffects.ini 4020-4037, "world shrouded everyone"). Low power takes down only
	// KINDOF_POWERED objects (Player.cpp 3250-3260), and ZH reruns that pass on every power change (Energy.cpp 228-249).
	// Ours: "disabled" already carries lowpower on the actors a brown-out takes down, so Condition covers the POWERED ones;
	// BrownOutCondition keeps a brown-out from counting on the rest. The first condition callback after creation only arms
	// the trait: nothing plays for the state an actor is born in.
	[Desc("Plays a sound at the actor when Condition (or BrownOutCondition during a brown-out) becomes true, and another when it ends.")]
	public class GeneralsDisabledSoundInfo : TraitInfo, IObservesVariablesInfo
	{
		[FieldLoader.Require]
		[ConsumedConditionReference]
		[Desc("The actor is down: EMP, subdual, a disabling weapon, and low power where low power takes it down.")]
		public readonly BooleanExpression Condition = null;

		[ConsumedConditionReference]
		[Desc("Used instead of Condition while the owner's power is Low or Critical, so a brown-out's own conditions do not count",
			"on an actor that is not KINDOF_POWERED in Zero Hour. Unset: Condition is used at every power level.")]
		public readonly BooleanExpression BrownOutCondition = null;

		[Desc("Clips played when the actor becomes disabled, one chosen at random.")]
		public readonly ImmutableArray<string> DownSounds = ImmutableArray<string>.Empty;
		[Desc("Clips played when the actor stops being disabled, one chosen at random.")]
		public readonly ImmutableArray<string> UpSounds = ImmutableArray<string>.Empty;
		[Desc("Volume of DownSounds, 1 being the clip's own.")]
		public readonly float DownVolume = 1f;
		[Desc("Volume of UpSounds, 1 being the clip's own.")]
		public readonly float UpVolume = 0.9f;

		public override object Create(ActorInitializer init) { return new GeneralsDisabledSound(this); }
	}

	public class GeneralsDisabledSound : INotifyCreated, IObservesVariables, INotifyPowerLevelChanged, INotifyOwnerChanged
	{
		readonly GeneralsDisabledSoundInfo info;
		PowerManager power;
		IReadOnlyDictionary<string, int> conditions;
		bool armed;
		bool down;

		public GeneralsDisabledSound(GeneralsDisabledSoundInfo info) { this.info = info; }

		void INotifyCreated.Created(Actor self)
		{
			power = self.Owner.PlayerActor.TraitOrDefault<PowerManager>();
		}

		IEnumerable<VariableObserver> IObservesVariables.GetVariableObservers()
		{
			var names = new HashSet<string>(info.Condition.Variables);
			if (info.BrownOutCondition != null)
				names.UnionWith(info.BrownOutCondition.Variables);

			yield return new VariableObserver(ConditionsChanged, names);
		}

		void ConditionsChanged(Actor self, IReadOnlyDictionary<string, int> variables)
		{
			conditions = variables;
			Update(self);
		}

		void INotifyPowerLevelChanged.PowerLevelChanged(Actor self) { Update(self); }

		void INotifyOwnerChanged.OnOwnerChanged(Actor self, Player oldOwner, Player newOwner)
		{
			power = newOwner.PlayerActor.TraitOrDefault<PowerManager>();
			Update(self);
		}

		bool IsDown()
		{
			var lowPower = power != null && power.PowerState != PowerState.Normal;
			return (lowPower && info.BrownOutCondition != null ? info.BrownOutCondition : info.Condition).Evaluate(conditions);
		}

		void Update(Actor self)
		{
			if (conditions == null)
				return;

			var now = IsDown();
			if (!armed)
			{
				armed = true;
				down = now;
				return;
			}

			if (now == down)
				return;

			down = now;
			if (self.IsDead || !self.IsInWorld || self.World.ShroudObscures(self.CenterPosition))
				return;

			var clips = now ? info.DownSounds : info.UpSounds;
			if (clips.Length > 0)
				Game.Sound.Play(SoundType.World, clips, self.World, self.CenterPosition, null, now ? info.DownVolume : info.UpVolume);
		}
	}
}
