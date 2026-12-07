using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace Rebus.AwsSnsAndSqsPerformanceTest
{
    internal class ProgramOptions
    {
        public TimeSpan Duration { get; private set; } = TimeSpan.FromSeconds(300);
        public IReadOnlyList<int> SizesKilobytes { get; private set; } = new[] { 4, 16, 32, 64, 128 };
        public string OutputPath { get; private set; } = Path.GetFullPath("LoadResults.md");
        public bool NoWait { get; private set; }

        // 0 = unbounded publishing (the original load test, meant for real AWS). See SendOptions.MaxInFlight.
        public int MaxInFlight { get; private set; }

        private TimeSpan? _drainTimeout;

        // defaults to 2 minutes when publishing is capped, otherwise none (the original behaviour)
        public TimeSpan DrainTimeout => _drainTimeout ?? (MaxInFlight > 0 ? TimeSpan.FromMinutes(2) : TimeSpan.Zero);

        // CI tells the 30 s/size PR pass apart from the full 5 min/size load test by this title
        public string Title => Duration >= TimeSpan.FromSeconds(300)
            ? $"Load test ({Duration.TotalSeconds:0} s/size)"
            : $"Performance (quick, {Duration.TotalSeconds:0} s/size)";

        public static ProgramOptions Parse(string[] args)
        {
            var options = new ProgramOptions();

            for (var i = 0; i < args.Length; i++)
            {
                switch (args[i])
                {
                    case "--duration":
                        options.Duration = TimeSpan.FromSeconds(int.Parse(Value(args, ++i, "--duration"), CultureInfo.InvariantCulture));
                        break;
                    case "--sizes":
                        options.SizesKilobytes = Value(args, ++i, "--sizes")
                            .Split(',', StringSplitOptions.RemoveEmptyEntries)
                            .Select(s => int.Parse(s.Trim(), CultureInfo.InvariantCulture))
                            .ToArray();
                        break;
                    case "--output":
                        options.OutputPath = Path.GetFullPath(Value(args, ++i, "--output"));
                        break;
                    case "--no-wait":
                        options.NoWait = true;
                        break;
                    case "--max-in-flight":
                        options.MaxInFlight = int.Parse(Value(args, ++i, "--max-in-flight"), CultureInfo.InvariantCulture);
                        break;
                    case "--drain-timeout":
                        options._drainTimeout = TimeSpan.FromSeconds(int.Parse(Value(args, ++i, "--drain-timeout"), CultureInfo.InvariantCulture));
                        break;
                    default:
                        throw new ArgumentException($"Unknown argument '{args[i]}'. Usage: [--duration <seconds>] [--sizes 4,16,32] [--output <path>] [--max-in-flight <n>] [--drain-timeout <seconds>] [--no-wait]");
                }
            }

            if (options.Duration <= TimeSpan.Zero || options.SizesKilobytes.Count == 0)
            {
                throw new ArgumentException("--duration must be positive and --sizes must list at least one size");
            }

            return options;
        }

        private static string Value(string[] args, int index, string name)
        {
            if (index >= args.Length)
            {
                throw new ArgumentException($"{name} needs a value");
            }

            return args[index];
        }
    }
}
