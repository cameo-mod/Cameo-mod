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
using OpenRA.Graphics;
using OpenRA.Mods.Common.Lint;
using OpenRA.Mods.Common.Traits;
using OpenRA.Mods.Common.Traits.Render;
using OpenRA.Traits;

// CRASH_REFS_01: rules that load clean and then throw, or lose a button, only in a game.
// Missing voice lines are already reported by the engine's CheckVoiceReferences in the same --check-yaml run.
namespace OpenRA.Mods.Cameo.Lint
{
	public class CheckSupportPowerPrerequisites : ILintRulesPass
	{
		// "actor/TraitInfo type@instance" -> why this power is right as it is. Nothing is excused today.
		static readonly Dictionary<string, string> Exceptions = [];

		// Without prerequisites a power's level is 0: the palette skips it, and the all-tech cheat takes the maximum of nothing.
		// A level without an icon throws in the palette as soon as that level is reached; the all-tech cheat reaches the highest one.
		void ILintRulesPass.Run(Action<string> emitError, Action<string> emitWarning, ModData modData, Ruleset rules)
		{
			foreach (var actorInfo in rules.Actors.Values)
			{
				foreach (var power in actorInfo.TraitInfos<SupportPowerInfo>())
				{
					var name = power.GetType().Name + (power.InstanceName != null ? "@" + power.InstanceName : "");
					if (Exceptions.ContainsKey(actorInfo.Name + "/" + name))
						continue;

					if (power.Prerequisites == null || power.Prerequisites.Count == 0)
					{
						emitError($"Actor `{actorInfo.Name}` support power `{name}` has no `Prerequisites`, so it never gets a button.");
						continue;
					}

					foreach (var level in power.Prerequisites.Keys)
						if (!power.Icons.ContainsKey(level))
							emitError($"Actor `{actorInfo.Name}` support power `{name}` has `Prerequisites` level {level} but no icon for it.");
				}
			}
		}
	}

	public class CheckDeathSequences : ILintSequencesPass
	{
		// The sequence name is DeathSequence + the number from DeathTypes, which CheckSequences cannot follow.
		void ILintSequencesPass.Run(Action<string> emitError, Action<string> emitWarning, ModData modData, Ruleset rules, SequenceSet sequences)
		{
			var factions = rules.Actors[SystemActors.World].TraitInfos<FactionInfo>().Select(f => f.InternalName).ToArray();
			foreach (var actorInfo in rules.Actors.Values)
			{
				var render = actorInfo.TraitInfoOrDefault<RenderSpritesInfo>();
				if (render == null || !actorInfo.HasTraitInfo<HealthInfo>())
					continue;

				var images = factions.Select(f => render.GetImage(actorInfo, f))
					.Append(render.GetImage(actorInfo, null))
					.Select(i => i.ToLowerInvariant())
					.ToHashSet();

				foreach (var death in actorInfo.TraitInfos<WithDeathAnimationInfo>().Where(d => d.UseDeathTypeSuffix))
				{
					foreach (var variant in death.DeathTypes.Values.SelectMany(v => v).Distinct())
					{
						var sequence = death.DeathSequence + variant;
						foreach (var image in images)
						{
							bool found;
							try
							{
								found = sequences.HasSequence(image, sequence);
							}
							catch (InvalidOperationException)
							{
								// An image without any sequences is CheckSequences' report.
								continue;
							}

							if (!found)
								emitError($"Actor `{actorInfo.Name}` can ask for death sequence `{sequence}`, " +
									$"which image `{image}` does not have ({sequences.TileSet}).");
						}
					}
				}
			}
		}
	}
}
