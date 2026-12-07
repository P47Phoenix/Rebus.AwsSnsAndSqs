using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using Rebus.AwsSnsAndSqsPerformanceTest.Markdown;
using Rebus.Config;
using Serilog;
using Logger = Serilog.Log;

namespace Rebus.AwsSnsAndSqsPerformanceTest
{
    using System.Threading.Tasks;

    public class Program
    {
        // Usage: Rebus.AwsSnsAndSqsPerformanceTest [--duration <seconds>] [--sizes 4,16,32,64,128] [--output <path>] [--max-in-flight <n>] [--drain-timeout <seconds>] [--no-wait]
        static int Main(string[] args)
        {
            var options = ProgramOptions.Parse(args);
            var failedScenarios = 0;

            try
            {
                Logger.Logger = new LoggerConfiguration()
                    .Enrich.WithRebusCorrelationId("Test-Run")
                     .WriteTo.File("logs-.txt", rollingInterval: RollingInterval.Day)
                     .CreateLogger();
                var markDownPage = new MarkDownPage();

                markDownPage.AddMarkDown(new Header
                {
                    HeaderLevel = HeaderLevel.One,
                    Text = options.Title
                });
                markDownPage.AddTextNewLine("Aws rebus sns and sqs load test results.");
                markDownPage.AddTextNewLine($"Each message size was published for {options.Duration.TotalSeconds:0} seconds.");
                markDownPage.AddTextNewLine("Test were run without compression or encryption.");
                markDownPage.AddTextNewLine("Added different message sizes to show performance difference.");
                markDownPage.AddTextNewLine("As always with tcp you want to keep your packet size below 64k.");
                markDownPage.AddTextNewLine("Keeping your messages below 32k will keep headers, etc from bumping your message over 64k.");
                markDownPage.AddTextNewLine("It will also help you keep your aws costs down as going over 64k will double your cost per message");

                if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("AWS_ENDPOINT_URL")))
                {
                    markDownPage.AddTextNewLine($"Run against {Environment.GetEnvironmentVariable("AWS_ENDPOINT_URL")} (an emulator such as LocalStack; in CI, on a GitHub runner): compare runs relative to each other, not to AWS throughput.");
                }

                if (options.MaxInFlight > 0)
                {
                    markDownPage.AddTextNewLine($"Publishing paused whenever {options.MaxInFlight} messages were published but not yet received, and each size drained for up to {options.DrainTimeout.TotalSeconds:0} seconds, so the rates are end to end and bound by delivery speed: do not compare them with an unbounded run.");
                }

                markDownPage.AddMarkDown(TextControl.Newline);
                markDownPage.AddMarkDown(TextControl.Newline);

                var tableControl = new TableControl();

                markDownPage.AddMarkDown(tableControl);

                tableControl.AddColumn("Test");
                tableControl.AddColumn("max # concurrent publishes");
                tableControl.AddColumn("Publish per second");
                tableControl.AddColumn("Receive # of workers");
                tableControl.AddColumn("Receive max parallelism");
                tableControl.AddColumn("# msgs Receive per second");
                tableControl.AddColumn("Messages sent");
                tableControl.AddColumn("Messages received");

                foreach (var size in options.SizesKilobytes)
                {
                    var succeeded = RunTest(
                        new SendOptions()
                        {
                            MessageSizeKilobytes = size,
                            MaxDegreeOfParallelism = 200,
                            MaxMessagesPerTask = 1,
                            HowLongToSend = options.Duration,
                            MaxInFlight = options.MaxInFlight,
                            DrainTimeout = options.DrainTimeout
                        },
                        new ReceiveOptions()
                        {
                            RebusMaxParallelism = 200,
                            RebusNumberOfWorkers = Environment.ProcessorCount
                        }, tableControl).GetAwaiter().GetResult();

                    if (!succeeded)
                    {
                        failedScenarios++;
                    }

                    // rewritten after every size, so a run killed by a CI timeout keeps the finished rows
                    WriteResults(markDownPage, options.OutputPath);
                }

                Console.WriteLine($"Load test result markdown: {options.OutputPath}");
            }
            catch (Exception error)
            {
                Console.Error.WriteLine($"Load test failed: {error}");
                return 1;
            }
            finally
            {
                Logger.CloseAndFlush();

                if (!options.NoWait)
                {
                    Console.WriteLine("Complete. Press enter to close.");
                    Console.ReadLine();
                }
            }

            // a scenario failing is reported in the table; only a run where nothing worked is an error
            return failedScenarios == options.SizesKilobytes.Count ? 1 : 0;
        }

        private static async Task<bool> RunTest(SendOptions sendOptions, ReceiveOptions receiveOptions, TableControl tableControl)
        {
            var result = await PerformanceTest.RunTest(sendOptions, receiveOptions);

            var text = $"send msgs at {sendOptions.MessageSizeKilobytes} kilobytes in size";

            if (result == null)
            {
                Console.WriteLine($"Test failed: {text}");

                tableControl.AddRow(new List<TableCellControl>()
                {
                    new TableCellControl(text),
                    new TableCellControl($"{sendOptions.MaxDegreeOfParallelism}"),
                    new TableCellControl("failed"),
                    new TableCellControl($"{receiveOptions.RebusNumberOfWorkers}"),
                    new TableCellControl($"{receiveOptions.RebusMaxParallelism}"),
                    new TableCellControl("failed"),
                    new TableCellControl("-"),
                    new TableCellControl("-"),
                });

                return false;
            }

            var messagesSentPerSecond = PerSecond(result.MessageSentTimes.MessagesSentCounter.Value, result.MessageSentTimes.MessageSentTimePerTimePeriod);

            var messagesReceivedPerSecond = PerSecond(result.MessageReceivedTimes.MessagesReceivedCounter.Value, result.MessageReceivedTimes.MessageRecievedTimePerTimePeriod.Elapsed);

            Console.WriteLine($"{text}: {messagesSentPerSecond} published/s, {messagesReceivedPerSecond} received/s");

            tableControl.AddRow(new List<TableCellControl>()
            {
                new TableCellControl(text),
                new TableCellControl($"{sendOptions.MaxDegreeOfParallelism}"),
                new TableCellControl(messagesSentPerSecond),
                new TableCellControl($"{receiveOptions.RebusNumberOfWorkers}"),
                new TableCellControl($"{receiveOptions.RebusMaxParallelism}"),
                new TableCellControl(messagesReceivedPerSecond),
                new TableCellControl($"{result.MessageSentTimes.MessagesSentCounter.Value}"),
                new TableCellControl($"{result.MessageReceivedTimes.MessagesReceivedCounter.Value}"),
            });

            return true;
        }

        private static void WriteResults(MarkDownPage markDownPage, string outputPath)
        {
            var outputDirectory = Path.GetDirectoryName(outputPath);
            if (!string.IsNullOrEmpty(outputDirectory))
            {
                Directory.CreateDirectory(outputDirectory);
            }

            using (FileStream fs = new FileStream(outputPath, FileMode.Create))
            {
                markDownPage.Write(fs);
            }
        }

        private static string PerSecond(long count, TimeSpan elapsed)
        {
            // nothing received leaves the receive stopwatch at zero: show 0 instead of NaN
            if (count <= 0 || elapsed.TotalSeconds <= 0)
            {
                return "0";
            }

            return (count / elapsed.TotalSeconds).ToString("0.0", CultureInfo.InvariantCulture);
        }
    }
}
