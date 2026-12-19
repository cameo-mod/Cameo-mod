#region Copyright & License Information
/*
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version.
 */
#endregion

using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public class BotRegionObservationTest
	{
		sealed class LegacyProvider : IBotRegionThreatProvider
		{
			public int RememberedEnemyThreatAt(CPos cell) => 0;
		}

		sealed class ReportingProvider : IBotRegionThreatProvider, IDisabledTrait
		{
			readonly BotRegionObservation observation;
			public ReportingProvider(BotRegionObservation observation, bool disabled = false) { this.observation = observation; IsTraitDisabled = disabled; }
			public bool IsTraitDisabled { get; }
			public int RememberedEnemyThreatAt(CPos cell) => 0;
			public bool TryGetRegionObservation(CPos cell, out BotRegionObservation result) { result = observation; return true; }
		}

		[Test]
		public void DiagnosticSelectionSkipsDisabledAndNonReportingProviders()
		{
			var clear = new BotRegionObservation(BotRegionObservationStatus.ObservedClear, BotRegionObservationSource.Team, 5, 1);
			var threat = new BotRegionObservation(BotRegionObservationStatus.RememberedThreat, BotRegionObservationSource.Own, 4, 1);
			IBotRegionThreatProvider[] providers = [new LegacyProvider(), new ReportingProvider(clear, true), new ReportingProvider(threat), new ReportingProvider(clear)];
			Assert.That(providers.TryFirstReportedObservation(CPos.Zero, out var selected), Is.True);
			Assert.That(selected, Is.EqualTo(threat));
			Assert.That(new IBotRegionThreatProvider[] { new LegacyProvider() }.TryFirstReportedObservation(CPos.Zero, out var missing), Is.False);
			Assert.That(missing.Status, Is.EqualTo(BotRegionObservationStatus.Unavailable));
		}

		[Test]
		public void LegacyZeroIsUnavailableNotObservedClear()
		{
			Assert.That(default(BotRegionObservation), Is.EqualTo(BotRegionObservation.Unavailable));
			IBotRegionThreatProvider provider = new LegacyProvider();
			Assert.That(provider.RememberedEnemyThreatAt(CPos.Zero), Is.Zero);
			Assert.That(provider.TryGetRegionObservation(CPos.Zero, out var observation), Is.False);
			Assert.That(observation.Status, Is.EqualTo(BotRegionObservationStatus.Unavailable));
			Assert.That(observation.Source, Is.EqualTo(BotRegionObservationSource.None));
			Assert.That(observation.LastObservedTick, Is.Null);
		}

		[Test]
		public void SourceRequiresTeamArmedAndFullEnemyCoverage()
		{
			Assert.That(BotRegionObservation.ChooseSource(true, true, true, true), Is.EqualTo(BotRegionObservationSource.Team));
			Assert.That(BotRegionObservation.ChooseSource(true, false, true, false), Is.EqualTo(BotRegionObservationSource.Own));
			Assert.That(BotRegionObservation.ChooseSource(false, true, true, false), Is.EqualTo(BotRegionObservationSource.Own));
			Assert.That(BotRegionObservation.ChooseSource(false, false, false, false), Is.EqualTo(BotRegionObservationSource.None));
			Assert.That(BotRegionObservation.ChooseSource(true, false, false, false), Is.EqualTo(BotRegionObservationSource.None));
			Assert.That(BotRegionObservation.ChooseSource(true, false, true, true), Is.EqualTo(BotRegionObservationSource.None), "partial board service cannot be labelled own");
			Assert.That(BotRegionObservation.ChooseSource(false, false, true, true), Is.EqualTo(BotRegionObservationSource.None), "disabled board with served enemies cannot be labelled own");
		}

		[Test]
		public void ClearNeedsCompleteFreshPositiveEvidenceAndThreatDoesNotExpire()
		{
			var source = BotRegionObservationSource.Team;
			var unknown = BotRegionObservation.FromEvidence(source, 7, true, false, null, false, null, 100, 10);
			Assert.That(unknown.Status, Is.EqualTo(BotRegionObservationStatus.UnexploredOrStale));
			var partial = BotRegionObservation.FromEvidence(source, 7, true, false, null, false, 99, 100, 10);
			Assert.That(partial.Status, Is.EqualTo(BotRegionObservationStatus.UnexploredOrStale));
			var clear = BotRegionObservation.FromEvidence(source, 7, true, false, null, true, 95, 100, 10);
			Assert.That(clear.Status, Is.EqualTo(BotRegionObservationStatus.ObservedClear));
			Assert.That(clear.LastObservedTick, Is.EqualTo(95));
			var stale = BotRegionObservation.FromEvidence(source, 7, true, false, null, true, 89, 100, 10);
			Assert.That(stale.Status, Is.EqualTo(BotRegionObservationStatus.UnexploredOrStale));
			var future = BotRegionObservation.FromEvidence(source, 7, true, false, null, true, 101, 100, 10);
			Assert.That(future.Status, Is.EqualTo(BotRegionObservationStatus.UnexploredOrStale));
			var threat = BotRegionObservation.FromEvidence(source, 7, true, true, 1, true, 99, 100, 10);
			Assert.That(threat.Status, Is.EqualTo(BotRegionObservationStatus.RememberedThreat));
			Assert.That(threat.LastObservedTick, Is.EqualTo(1));
			Assert.That(BotRegionObservation.FromEvidence(source, 7, false, false, null, true, 99, 100, 10).Status,
				Is.EqualTo(BotRegionObservationStatus.Unavailable));
		}

		[Test]
		public void KeyChangeInvalidatesEvidenceAndSameKeyKeepsIt()
		{
			var view = new BotRegionObservationView(1);
			var ownKey = new BotRegionObservationViewKey(BotRegionObservationSource.Own, 4, 1, 2, 3, 4);
			view.SetKey(ownKey);
			Assert.That(view.TryRecord(12, true, false, null, true, 10), Is.True);
			Assert.That(view.TryRecord(13, true, false, null, true, 10), Is.False);
			Assert.That(view.TryGet(13, 10, 5, out _), Is.False);
			Assert.That(view.TryGet(12, 10, 5, out var own), Is.True);
			Assert.That(own.Source, Is.EqualTo(BotRegionObservationSource.Own));
			Assert.That(own.Status, Is.EqualTo(BotRegionObservationStatus.ObservedClear));
			Assert.That(view.TryGet(12, 16, 5, out var aged), Is.True);
			Assert.That(aged.Status, Is.EqualTo(BotRegionObservationStatus.UnexploredOrStale));
			view.SetKey(ownKey);
			Assert.That(view.TryGet(12, 10, 5, out _), Is.True, "same key must not clear the view");
			view.SetKey(new BotRegionObservationViewKey(BotRegionObservationSource.Team, 4, 1, 2, 3, 4));
			Assert.That(view.TryGet(12, 16, 5, out var afterReset), Is.False);
			Assert.That(afterReset.Status, Is.EqualTo(BotRegionObservationStatus.Unavailable));
			Assert.That(view.TryRecord(12, true, true, 1, false, null), Is.True);
			Assert.That(view.TryGet(12, 100, 5, out var team), Is.True);
			Assert.That(team.Source, Is.EqualTo(BotRegionObservationSource.Team));
			Assert.That(team.Status, Is.EqualTo(BotRegionObservationStatus.RememberedThreat));
			var indexCalls = 0;
			Assert.That(view.TryGetCell(CPos.Zero, _ => false, _ => { indexCalls++; return 12; }, 100, 5, out var outside), Is.False);
			Assert.That(indexCalls, Is.Zero);
			Assert.That(outside.Status, Is.EqualTo(BotRegionObservationStatus.Unavailable));
			Assert.That(view.TryGetCell(CPos.Zero, _ => true, _ => -1, 100, 5, out var unsupported), Is.False);
			Assert.That(unsupported.Status, Is.EqualTo(BotRegionObservationStatus.Unavailable));
			view.SetKey(new BotRegionObservationViewKey(BotRegionObservationSource.Team, 4, 2, 2, 3, 4));
			Assert.That(view.TryGet(12, 100, 5, out _), Is.False, "footprint revision invalidates");
			Assert.That(view.TryRecord(12, true, true, 1, false, null), Is.True);
			view.SetKey(new BotRegionObservationViewKey(BotRegionObservationSource.Team, 4, 2, 3, 3, 4));
			Assert.That(view.TryGet(12, 100, 5, out _), Is.False, "ownership revision invalidates");
			Assert.That(view.TryRecord(12, true, true, 1, false, null), Is.True);
			view.SetKey(new BotRegionObservationViewKey(BotRegionObservationSource.Team, 4, 2, 3, 4, 4));
			Assert.That(view.TryGet(12, 100, 5, out _), Is.False, "enemy-set revision invalidates");
		}

		[Test]
		public void RememberedDefenceProviderHasOneReviewedImplementer()
		{
			var root = new DirectoryInfo(AppContext.BaseDirectory);
			while (root != null && !File.Exists(Path.Combine(root.FullName, "mod.config")))
				root = root.Parent;
			Assert.That(root, Is.Not.Null);
			var modules = new[] { "OpenRA.Mods.CA", "OpenRA.Mods.Cameo", "OpenRA.Mods.Fransbot" };
			var classes = modules.SelectMany(module => Directory.EnumerateFiles(Path.Combine(root.FullName, module), "*.cs", SearchOption.AllDirectories))
				.SelectMany(path => Regex.Matches(File.ReadAllText(path), @"\bclass\s+(\w+)\s*:\s*[^{};]*\bIBotRememberedDefenceProvider\b")
					.Cast<Match>().Select(match => match.Groups[1].Value)).ToArray();
			Assert.That(classes, Is.EquivalentTo(new[] { "MasterAiBotModule" }), "a second provider needs reviewed identity handling");
		}

		[Test]
		public void RegionThreatImplementersAndStatusReportersArePinnedSeparately()
		{
			var root = new DirectoryInfo(AppContext.BaseDirectory);
			while (root != null && !File.Exists(Path.Combine(root.FullName, "mod.config")))
				root = root.Parent;
			Assert.That(root, Is.Not.Null);
			var modules = new[] { "OpenRA.Mods.CA", "OpenRA.Mods.Cameo", "OpenRA.Mods.Fransbot" };
			var files = modules.SelectMany(module => Directory.EnumerateFiles(Path.Combine(root.FullName, module), "*.cs", SearchOption.AllDirectories)).ToArray();
			var implementers = files.SelectMany(path => Regex.Matches(File.ReadAllText(path), @"\bclass\s+(\w+)\s*:\s*[^{};]*\bIBotRegionThreatProvider\b")
				.Cast<Match>().Select(match => match.Groups[1].Value)).ToArray();
			Assert.That(implementers, Is.EquivalentTo(new[] { "MasterAiBotModule", "ScoutBotModule" }), "a new provider needs an explicit merge review");

			// The default interface member is not a reporter. Register each real reporter in this pin when it lands.
			var reporters = files.Where(path => Path.GetFileName(path) != "IBotRegionThreatProvider.cs")
				.Where(path => Regex.IsMatch(File.ReadAllText(path), @"\bbool\s+(?:IBotRegionThreatProvider\.)?TryGetRegionObservation\s*\("))
				.Select(Path.GetFileName).ToArray();
			Assert.That(reporters, Is.Empty, "a reporter needs a reviewed authoritative merge before a consumer uses it");
		}

		[Test]
		public void CursorResumesByStableIdAcrossCandidateChangesAndHonoursBudget()
		{
			var cursor = new BotSectorCursor();
			cursor.BeginEvaluation(3, 2);
			Assert.That(cursor.TryNext(new[] { 10, 20, 30 }, out var first), Is.True);
			Assert.That(first, Is.EqualTo(10));
			Assert.That(cursor.TryNext(new[] { 10, 20, 30 }, out var second), Is.True);
			Assert.That(second, Is.EqualTo(20));
			Assert.That(cursor.TryNext(new[] { 10, 20, 30 }, out _), Is.False);
			cursor.BeginEvaluation(3, 2);
			Assert.That(cursor.TryNext(new[] { 5, 25, 30 }, out var afterChange), Is.True);
			Assert.That(afterChange, Is.EqualTo(25), "deleted last ID and an inserted lower ID do not skip the next higher ID");
			Assert.That(cursor.TryNext(new[] { 5, 25, 30 }, out var final), Is.True);
			Assert.That(final, Is.EqualTo(30));
			cursor.BeginEvaluation(3, 1);
			Assert.That(cursor.TryNext(new[] { 5, 25, 30 }, out var wrapped), Is.True);
			Assert.That(wrapped, Is.EqualTo(5));
			cursor.Reset();
			Assert.That(cursor.TryNext(new[] { 5 }, out _), Is.False);
		}
	}
}
