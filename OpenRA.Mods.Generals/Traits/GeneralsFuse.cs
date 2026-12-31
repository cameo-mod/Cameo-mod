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
using System.Numerics;
using OpenRA.Graphics;
using OpenRA.Mods.Common.Traits;
using OpenRA.Primitives;
using OpenRA.Traits;

namespace OpenRA.Mods.Generals.Traits
{
	/// <summary>The count of a lit fuse, which needs no game world, so it can be tested.</summary>
	public sealed class GeneralsFuseCount
	{
		int delay;

		public bool Lit { get; private set; }
		public int Left { get; private set; }
		public bool Done => Lit && Left <= 0;

		/// <summary>True when this call lights the fuse. A lit fuse is not lit again and cannot be called off.</summary>
		public bool Light(int ticks)
		{
			if (Lit)
				return false;

			Lit = true;
			delay = ticks;
			Left = ticks;
			return true;
		}

		/// <summary>One tick of the count. A paused fuse keeps what is left. True on the ticks that warn: the first, then every beat.</summary>
		public bool Tick(bool paused, int beat)
		{
			if (!Lit || paused || Left <= 0)
				return false;

			var warns = beat > 0 && (delay - Left) % beat == 0;
			Left--;
			return warns;
		}
	}

	[Desc("A fuse between setting a unit off and its blast. It is lit the first time the trait is enabled, cannot be called off and",
		"waits while the trait is paused. It warns by sound and a white blink, and grants a condition when it has burned down.")]
	public sealed class GeneralsFuseInfo : PausableConditionalTraitInfo
	{
		[Desc("Ticks from lighting to the end (at normal speed 25 ticks are one second).")]
		public readonly int Delay = 50;

		[Desc("Condition held from the lighting on.")]
		[GrantedConditionReference]
		public readonly string LitCondition = "fuse-lit";

		[Desc("Condition granted when the fuse has burned down.")]
		[GrantedConditionReference]
		public readonly string DoneCondition = "fuse-done";

		[Desc("Warning sound, played at the lighting and then every BeatTicks, for the players who see the unit.")]
		public readonly string WarningSound = "gdembeep.aud";

		[Desc("Ticks between warnings.")]
		public readonly int BeatTicks = 25;

		[Desc("Ticks the unit is drawn white at each warning. 0 for no blink.")]
		public readonly int BlinkTicks = 4;

		public override object Create(ActorInitializer init) { return new GeneralsFuse(this); }
	}

	public sealed class GeneralsFuse : PausableConditionalTrait<GeneralsFuseInfo>, ITick, IRenderModifier, ISync
	{
		readonly GeneralsFuseCount count = new();
		bool asked;
		int litToken = Actor.InvalidConditionToken;
		int doneToken = Actor.InvalidConditionToken;

		// Drawing only.
		int blink;

		[VerifySync]
		bool Lit => count.Lit;

		[VerifySync]
		int Left => count.Left;

		public GeneralsFuse(GeneralsFuseInfo info)
			: base(info) { }

		protected override void TraitEnabled(Actor self)
		{
			asked = true;
		}

		void ITick.Tick(Actor self)
		{
			if (blink > 0)
				blink--;

			if (asked && count.Light(Info.Delay))
			{
				self.TraitOrDefault<GeneralsDisguise>()?.End(self);
				litToken = self.GrantCondition(Info.LitCondition);
			}

			if (count.Tick(IsTraitPaused, Info.BeatTicks))
				Warn(self);

			if (count.Done && doneToken == Actor.InvalidConditionToken && !IsTraitPaused)
				doneToken = self.GrantCondition(Info.DoneCondition);
		}

		void Warn(Actor self)
		{
			blink = Info.BlinkTicks;
			if (!string.IsNullOrEmpty(Info.WarningSound) && !self.World.FogObscures(self))
				Game.Sound.Play(SoundType.World, Info.WarningSound, self.CenterPosition);
		}

		IEnumerable<IRenderable> IRenderModifier.ModifyRender(Actor self, WorldRenderer wr, IEnumerable<IRenderable> r)
		{
			if (blink <= 0)
				return r;

			return r.Select(x => x is IModifyableRenderable m ? m.WithTint(Vector3.One, m.TintModifiers | TintModifiers.ReplaceColor) : x);
		}

		IEnumerable<Rectangle> IRenderModifier.ModifyScreenBounds(Actor self, WorldRenderer wr, IEnumerable<Rectangle> bounds)
		{
			return bounds;
		}
	}
}
