//////////////////////////////////////////////////////////////////////
// ARGUMENTS
//////////////////////////////////////////////////////////////////////

var target = Argument("target", "Default");
var configuration = Argument("Configuration", "Release");

var buildNumber = EnvironmentVariable("CI_PIPELINE_IID");
var isProtected = EnvironmentVariable("CI_COMMIT_REF_PROTECTED");
var nugetApiKey = EnvironmentVariable("NUGET_API_KEY");
var branch = EnvironmentVariable("CI_COMMIT_BRANCH");

//////////////////////////////////////////////////////////////////////
// PREPARATION
//////////////////////////////////////////////////////////////////////

var outputDir = Directory("./nupkgs");  // The output directory the build artefacts saved too
var testResultsDir = Directory("./test-results");
var solution = "./Rebus.AwsSnsAndSqs.sln";
var projectToPackage = "./Rebus.AwsSnsAndSqs/Rebus.AwsSnsAndSqs.csproj";
var testProject = "./Rebus.AwsSnsAndSqsTests/Rebus.AwsSnsAndSqsTests.csproj";
var packageName = "Rebus.AwsSnsAndSqs";
string packageVersion = null;

//////////////////////////////////////////////////////////////////////
// TASKS
//////////////////////////////////////////////////////////////////////

Task("Setup")
    .Does(() =>
    {
        if(string.IsNullOrWhiteSpace(branch))
        {
            Information("Setup for local build");
            buildNumber = "1";
            isProtected = "False";
            nugetApiKey = "Not for your eyes";
            branch = "local";
        }

        if(branch.Equals("master", StringComparison.InvariantCultureIgnoreCase))
        {
            packageVersion  = $"8.0.{buildNumber}";
        }
        else
        {
            // SemVer prerelease labels allow only [0-9A-Za-z-] (e.g. PR refs look like "12/merge")
            var cleanBranchName = System.Text.RegularExpressions.Regex.Replace(branch, "[^0-9A-Za-z-]", "-");
            packageVersion  = $"8.0.{buildNumber}-{cleanBranchName}";
        }

        Information($"Package version {packageVersion}");
    });

Task("Clean")
    .IsDependentOn("Setup")
    .Does(() =>
{
    CleanDirectory(outputDir);
    CleanDirectory(testResultsDir);

    DotNetClean(solution, new DotNetCleanSettings()
    {
        Configuration = configuration
    });
});

Task("Build")
    .IsDependentOn("Clean")
    .Does(() =>
{
    DotNetBuild(solution, new DotNetBuildSettings()
    {
        Configuration = configuration,
        MSBuildSettings = new DotNetMSBuildSettings().SetVersion(packageVersion)
    });
});

// Integration tests: need SQS/SNS. CI runs LocalStack and sets AWS_ENDPOINT_URL; locally see CONTRIBUTE.md.
Task("Test")
    .IsDependentOn("Build")
    .Does(() =>
{
    DotNetTest(testProject, new DotNetTestSettings()
    {
        Configuration = configuration,
        NoBuild = true,
        ResultsDirectory = testResultsDir,
        Loggers = new[] { "trx;LogFileName=test-results.trx", "console;verbosity=normal" },
        Collectors = new[] { "XPlat Code Coverage" }
    });
});

Task("Pack")
    .IsDependentOn("Test")
    .Does(() =>
    {
        DotNetPack(projectToPackage, new DotNetPackSettings
        {
            Configuration = configuration,
            OutputDirectory = outputDir,
            NoBuild = true,
            IncludeSource = true,
            IncludeSymbols = true,
            SymbolPackageFormat = "snupkg",
            MSBuildSettings = new DotNetMSBuildSettings().WithProperty("PackageVersion", packageVersion)
        });
    });

Task("Push")
    .IsDependentOn("Pack")
    .Does(() =>
    {
        if(isProtected.Equals(bool.TrueString, StringComparison.InvariantCultureIgnoreCase))
        {
            Information("In protected branch");
            DotNetNuGetPush($"{outputDir}/{packageName}.{packageVersion}.nupkg", new DotNetNuGetPushSettings {
                Source = "https://api.nuget.org/v3/index.json",
                ApiKey = nugetApiKey,
                SkipDuplicate = true
            });
        }
        else
        {
            Warning("Branch is not protect. Package will not be pushed to nuget");
        }
    });

//////////////////////////////////////////////////////////////////////
// TASK TARGETS
//////////////////////////////////////////////////////////////////////

Task("Default")
    .IsDependentOn("Push");

//////////////////////////////////////////////////////////////////////
// EXECUTION
//////////////////////////////////////////////////////////////////////

RunTarget(target);
