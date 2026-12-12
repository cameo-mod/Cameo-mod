using System;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Cameo.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public sealed class DevelopmentLoggingBinaryExclusionTest
	{
		static readonly string[] FlightRecorderTypes =
		{
			"OpenRA.Mods.Cameo.Traits.FlightRecorderCore",
			"OpenRA.Mods.Cameo.Traits.FlightRecorderPilot",
			"OpenRA.Mods.Cameo.Traits.FlightIncidents",
			"OpenRA.Mods.Cameo.Traits.FlightRecord",
			"OpenRA.Mods.Cameo.Traits.FlightProducerReceipt",
			"OpenRA.Mods.Cameo.Traits.FlightKind",
			"OpenRA.Mods.Cameo.Traits.FlightResult",
			"OpenRA.Mods.Cameo.Traits.AiLogStreamReceipt",
			"OpenRA.Mods.Cameo.Traits.AiLogStreamSnapshot",
			"OpenRA.Mods.CA.Traits.IFlightRecorderSink",
			"OpenRA.Mods.CA.Traits.FlightExpansionObservation",
		};

		static bool ExcludesDev(string[] assemblyReferences, string[] typeNames) =>
			!assemblyReferences.Any(n => n == "OpenRA.Mods.Cameo.Dev") &&
			!typeNames.Any(n => n.StartsWith("OpenRA.Mods.Cameo.Dev.", StringComparison.Ordinal) ||
				FlightRecorderTypes.Any(t => n == t || n.StartsWith(t + "+", StringComparison.Ordinal)) ||
				n == "OpenRA.Mods.Cameo.Traits.AiLogFileAppender" ||
				n == "OpenRA.Mods.Cameo.Traits.AiLogWriteQueue" ||
				n == "OpenRA.Mods.Cameo.Traits.AiLogWriteRequest" ||
				n == "OpenRA.Mods.Cameo.Traits.AiLogWriteTiming" ||
				n == "OpenRA.Mods.Cameo.Traits.AiLogWriteSink" ||
				n == "OpenRA.Mods.Cameo.Traits.AiEconomyHealthLogWriter" ||
				n == "OpenRA.Mods.CA.Traits.BotModules.BotPassiveDiagnosticWriter");

#if !CAMEO_DEV_LOGGING
		// Release-only: IFlightRecorderSink and FlightExpansionObservation are declared under
		// #if CAMEO_DEV_LOGGING (CameoLogHub.cs), so a DEV build of OpenRA.Mods.CA contains them by design.
		[Test]
		public void ResidentAssembliesContainNoDevWriterOrReference()
		{
			foreach (var assembly in new[] { typeof(CameoLogHub).Assembly, typeof(AiMatchLogWriter).Assembly })
			{
				// GetTypes failures fail the test; a partial or unreadable scan is never accepted.
				var types = assembly.GetTypes().Select(t => t.FullName ?? "").ToArray();
				var references = assembly.GetReferencedAssemblies().Select(a => a.Name ?? "").ToArray();
				Assert.That(ExcludesDev(references, types), Is.True, assembly.FullName);
				Assert.That(ExcludesDev(references.Append("OpenRA.Mods.Cameo.Dev").ToArray(), types), Is.False,
					"a DEV-reference mutant must be rejected");
			}
		}
#endif

		[Test]
		public void RecorderTypeMutantsAreRejected()
		{
			foreach (var name in FlightRecorderTypes)
			{
				Assert.That(ExcludesDev(Array.Empty<string>(), new[] { name }), Is.False, name);
				Assert.That(ExcludesDev(Array.Empty<string>(), new[] { name + "+Nested" }), Is.False, name);
				Assert.That(ExcludesDev(Array.Empty<string>(), new[] { name + "Unrelated" }), Is.True, name);
			}
		}

		[Test]
		public void UnflaggedTestOutputHasNoMountedDevPackage()
		{
			var output = AppContext.BaseDirectory;
			Assert.That(File.Exists(Path.Combine(output, "OpenRA.Mods.Cameo.Dev.dll")), Is.False);
			Assert.That(Directory.Exists(Path.Combine(output, "mods", "cameo-dev")), Is.False);
			Assert.That(Directory.Exists(Path.Combine(output, "mods", "cameo", "rules", "dev")), Is.False);
		}
	}
}
