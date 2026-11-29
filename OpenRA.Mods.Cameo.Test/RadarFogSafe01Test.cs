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
using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenRA.Mods.Cameo.Traits.BotModules;

namespace OpenRA.Mods.Cameo.Test
{
	// ARCH-018 (row radar_fog_safe): the radar bot path admits an actor the player cannot see now only from its frozen
	// record. It never reads the live actor, its modifiers, or HasRenderables there. Seam tests on the pure admission,
	// plus source pins for the live-read order, the headless/rendered equivalence, and the two UI-only uses.
	[TestFixture]
	public class RadarFogSafe01Test
	{
		const string RadarPath = "mods/Cameo/Traits/BotModules/RadarContactsBotModule.cs";

		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file));

		static bool Admit(bool hasRecord = true, bool valid = true, bool hidden = false,
			bool dotInfo = true, bool allied = false, bool shroud = false)
			=> RadarContactsBotModule.RememberedContactAdmitted(hasRecord, valid, hidden, dotInfo, allied, shroud);

		[Test]
		public void NeverObservedActorIsNotAdmitted()
		{
			Assert.That(Admit(hasRecord: false, valid: false), Is.False);
		}

		[Test]
		public void HiddenRecordIsNotAdmitted()
		{
			Assert.That(Admit(hidden: true), Is.False);
		}

		[Test]
		public void InvalidatedRecordIsNotAdmitted()
		{
			Assert.That(Admit(valid: false), Is.False);
		}

		[Test]
		public void FoggedRecordOfAnActorThatDiedStaysAdmittedAtItsLastSeenCell()
		{
			// Death while fogged is not read: the valid, not-hidden snapshot stays until the record is invalidated.
			Assert.That(Admit(), Is.True);
		}

		[Test]
		public void RecordWithoutDotInfoIsNotAdmitted()
		{
			Assert.That(Admit(dotInfo: false), Is.False);
		}

		[Test]
		public void AlliedLookingRecordIsNotAdmitted()
		{
			Assert.That(Admit(allied: true), Is.False);
		}

		[Test]
		public void ShroudedRecordIsNotAdmitted()
		{
			Assert.That(Admit(shroud: true), Is.False);
		}

		[Test]
		public void AdmissionSeamTakesNoRenderableInput()
		{
			// Headless and rendered runs must agree, so the admission cannot depend on a renderable.
			var text = Source(RadarPath);
			var start = text.IndexOf("RememberedContactAdmitted(bool", StringComparison.Ordinal);
			Assert.That(start, Is.GreaterThan(0));
			var header = text.Substring(start, text.IndexOf(')', start) - start);
			Assert.That(header, Does.Not.Contain("enderable"));
		}

		[Test]
		public void RememberedPathNeverReadsTheLiveActor()
		{
			var text = Source(RadarPath);
			var tail = text.Substring(text.IndexOf("void AddRemembered(", StringComparison.Ordinal));
			Assert.That(tail, Does.Not.Contain("HasRenderables"));
			Assert.That(tail, Does.Not.Contain("Renderables"));
			Assert.That(tail, Does.Not.Contain("IsInWorld"));
			Assert.That(tail, Does.Not.Contain("IsDead"));
			Assert.That(tail, Does.Not.Contain(".Location"));
			Assert.That(tail, Does.Not.Contain("TraitsImplementing"));
		}

		[Test]
		public void LiveActorIsReadOnlyAfterTheFogGate()
		{
			var text = Source(RadarPath);
			var add = text.Substring(text.IndexOf("void AddContact(", StringComparison.Ordinal));
			var gate = add.IndexOf("CanBeViewedByPlayer(player)", StringComparison.Ordinal);
			Assert.That(gate, Is.GreaterThan(0));
			Assert.That(gate, Is.LessThan(add.IndexOf("IsInWorld", StringComparison.Ordinal)));
			Assert.That(gate, Is.LessThan(add.IndexOf("a.Location", StringComparison.Ordinal)));
		}

		[Test]
		public void HasRenderablesIsReadOnlyOnTheClassicBranch()
		{
			var text = Source(RadarPath);
			var reads = text.Split('\n').Where(l => l.Contains("frozen.HasRenderables")).ToArray();
			Assert.That(reads, Has.Length.EqualTo(1));
			Assert.That(reads[0], Does.Contain("!FogSafeOn &&"));
		}

		[Test]
		public void FogSafeAdmissionIsOffInCodeAndArmedForGenericInYaml()
		{
			Assert.That(new RadarContactsBotModuleInfo().FogSafeAdmission, Is.False);

			var yaml = Source("packaging/ai.yaml");
			var block = yaml.Substring(yaml.IndexOf("RadarContactsBotModule:", StringComparison.Ordinal));
			block = block.Substring(0, block.IndexOf("CONTEXT-PROVIDERS", StringComparison.Ordinal));
			Assert.That(block, Does.Contain("FogSafeAdmission: true"));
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
		public void RememberedEnumerationUsesTheProviderRadius()
		{
			Assert.That(
				Source("mods/Cameo/Traits/CameoRangedGpsProvider.cs"),
				Does.Contain("internal WDist ProximityRange => Info.Range;"));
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
