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
using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenRA.Mods.Cameo.Effects;
using OpenRA.Mods.Cameo.Traits.BotModules;

namespace OpenRA.Mods.Cameo.Test
{
	// ARCH-018 (row radar_fog_safe), Orchestrator ruling: a drawn radar dot is an allowed observation, so the bot's
	// contact set is the renderer's dot set. Under the row only the portrait term changes (sim-side form instead of
	// the render-tick HasRenderables). Seam tests on the renderer predicate, the sim-side term, a parity table, and pins.
	[TestFixture]
	public class RadarFogSafe01Test
	{
		const string RadarPath = "mods/Cameo/Traits/BotModules/RadarContactsBotModule.cs";

		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file));

		// A dot the renderer draws: enabled, watcher granted, no portrait, not allied-looking, no modifier, not shrouded,
		// provider in range, not already visible. Each test flips exactly one term.
		static bool Dot(bool traitDisabled = false, bool watcher = true, bool portrait = false, bool allied = false,
			bool modifier = false, bool shroud = false, bool provider = true, bool visible = false)
			=> CameoRangedGpsDotEffect.ShouldRenderDot(traitDisabled, watcher, portrait, allied, modifier, shroud, provider, visible);

		[Test]
		public void UnseenActorInProviderRangeGetsADot()
		{
			// Never observed, no record: the human sees a live dot there, so the bot admits it too.
			Assert.That(Dot(), Is.True);
		}

		[Test]
		public void PortraitShownSuppressesTheDot()
		{
			Assert.That(Dot(portrait: true), Is.False);
		}

		[Test]
		public void VisibleActorGetsNoDot()
		{
			Assert.That(Dot(visible: true), Is.False);
		}

		[Test]
		public void HiddenActorGetsNoDot()
		{
			Assert.That(Dot(modifier: true), Is.False);
		}

		[Test]
		public void ShroudedActorGetsNoDot()
		{
			Assert.That(Dot(shroud: true), Is.False);
		}

		[Test]
		public void AlliedLookingActorGetsNoDot()
		{
			Assert.That(Dot(allied: true), Is.False);
		}

		[Test]
		public void ActorOutOfProviderRangeGetsNoDot()
		{
			Assert.That(Dot(provider: false), Is.False);
		}

		[Test]
		public void DisabledDotOrNoWatcherGetsNoDot()
		{
			Assert.That(Dot(traitDisabled: true), Is.False);
			Assert.That(Dot(watcher: false), Is.False);
		}

		[Test]
		public void SimSidePortraitIsAValidFoggedNotShroudedRecord()
		{
			Assert.That(RadarContactsBotModule.PortraitVisibleSimSide(true, true, true, false), Is.True);
			Assert.That(RadarContactsBotModule.PortraitVisibleSimSide(false, false, false, false), Is.False); // no record
			Assert.That(RadarContactsBotModule.PortraitVisibleSimSide(true, false, true, false), Is.False); // invalidated
			Assert.That(RadarContactsBotModule.PortraitVisibleSimSide(true, true, false, false), Is.False); // not fogged
			Assert.That(RadarContactsBotModule.PortraitVisibleSimSide(true, true, true, true), Is.False); // shrouded
		}

		[Test]
		public void PortraitTermMatchesTheRendererExceptWhereNoRenderablesWereDrawn()
		{
			// Parity table over the FrozenActor state a fogged, valid record can be in. The renderer's term is
			// HasRenderables = !Shrouded && renderables present (FrozenActor.cs). The sim-side term is valid && fogged
			// && !shrouded. Visible (not fogged) rows are masked by alreadyVisible, so they are not compared here.
			// The only disagreement must be a record that is not shrouded but never had renderables drawn.
			var mismatches = new List<string>();
			foreach (var shrouded in new[] { false, true })
				foreach (var renderables in new[] { false, true })
				{
					var renderer = !shrouded && renderables;
					var sim = RadarContactsBotModule.PortraitVisibleSimSide(true, true, true, shrouded);
					if (renderer != sim)
						mismatches.Add($"shrouded={shrouded} renderables={renderables}");
				}

			Assert.That(mismatches, Is.EqualTo(new[] { "shrouded=False renderables=False" }));
		}

		[Test]
		public void BotAdmitsWithTheRenderersOwnPredicate()
		{
			Assert.That(Source(RadarPath), Does.Contain("CameoRangedGpsDotEffect.ShouldRenderDot("));
		}

		[Test]
		public void CandidateLoopIsTheClassicFilter()
		{
			Assert.That(Source(RadarPath), Does.Contain("if (a.IsInWorld && !a.IsDead && seen.Add(a.ActorID))"));
		}

		[Test]
		public void NoContactIsEmittedFromAFrozenRecord()
		{
			var text = Source(RadarPath);
			Assert.That(text, Does.Not.Contain("FrozenActorsInCircle"));
			Assert.That(text, Does.Not.Contain("AddRemembered"));
		}

		[Test]
		public void HasRenderablesIsReadOnlyOnTheClassicTerm()
		{
			var text = Source(RadarPath);
			var reads = text.Split('\n').Where(l => l.Contains("frozen.HasRenderables")).ToArray();
			Assert.That(reads, Has.Length.EqualTo(1));
			Assert.That(reads[0], Does.Contain("frozen != null && frozen.HasRenderables"));
			Assert.That(text, Does.Contain("? PortraitVisibleSimSide("));
		}

		[Test]
		public void PortraitSeamTakesNoRenderableInput()
		{
			var text = Source(RadarPath);
			var start = text.IndexOf("PortraitVisibleSimSide(bool", StringComparison.Ordinal);
			Assert.That(start, Is.GreaterThan(0));
			var header = text.Substring(start, text.IndexOf(')', start) - start);
			Assert.That(header, Does.Not.Contain("enderable"));
		}

		[Test]
		public void FogSafeAdmissionIsOffInCodeAndNotArmedInYaml()
		{
			Assert.That(new RadarContactsBotModuleInfo().FogSafeAdmission, Is.False);

			var yaml = Source("packaging/ai.yaml");
			var block = yaml.Substring(yaml.IndexOf("RadarContactsBotModule:", StringComparison.Ordinal));
			block = block.Substring(0, block.IndexOf("CONTEXT-PROVIDERS", StringComparison.Ordinal));
			Assert.That(block, Does.Not.Contain("FogSafeAdmission: true"), "switch OFF (r_05 ruling): the shipped YAML does not arm it");
			Assert.That(block, Does.Contain("RequiresCondition: genericbot && radar_contacts"));
		}

		[Test]
		public void AblationRowIsDefined()
		{
			Assert.That(
				Source("mods/CA/Traits/BotModules/BotModuleLogic/AblationIds.RadarFogSafe.cs"),
				Does.Contain("RadarFogSafe = \"radar_fog_safe\""));
		}

		[Test]
		public void UiOnlyRenderableUsesStayUntouched()
		{
			Assert.That(Source("mods/Cameo/Effects/CameoRangedGpsDotEffect.cs"),
				Does.Contain("state.FrozenActor.HasRenderables"));
			Assert.That(Source("mods/Cameo/Orders/CustomFormationsOrderGeneratorBase.cs"),
				Does.Contain("a.HasRenderables"));
		}
	}
}
