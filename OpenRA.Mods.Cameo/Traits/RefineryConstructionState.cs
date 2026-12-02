#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version.
 */
#endregion

using System.Collections.Generic;
using OpenRA.Traits;

namespace OpenRA.Mods.Cameo.Traits
{
	[Desc("Exposes the existing build-incomplete condition to own refinery planning.")]
	public sealed class RefineryConstructionStateInfo : TraitInfo, IObservesVariablesInfo
	{
		[ConsumedConditionReference]
		public readonly string Condition = "build-incomplete";
		public override object Create(ActorInitializer init) => new RefineryConstructionState(this);
	}

	public sealed class RefineryConstructionState : IObservesVariables
	{
		readonly RefineryConstructionStateInfo info;
		public bool IsIncomplete { get; private set; }
		public RefineryConstructionState(RefineryConstructionStateInfo info) { this.info = info; }
		IEnumerable<VariableObserver> IObservesVariables.GetVariableObservers()
		{
			yield return new VariableObserver(Changed, [info.Condition]);
		}
		void Changed(Actor self, IReadOnlyDictionary<string, int> variables)
		{
			IsIncomplete = variables.TryGetValue(info.Condition, out var value) && value > 0;
		}
	}
}
