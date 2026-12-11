# Contribute

Rebus.AwsSnsAndSqs is an Open source project. Pull requests are welcomed from anyone.

I do prefer it if we communicate a little bit before you send PRs, though. This is because I value your time, and it would be a shame if you spent time working on something that could be made better in another way, or wasn't actually needed because what you wanted to achieve could be done better in another way, etc.

## Quick Start

1. Fork this repository ([Fork A Repo @ GitHub docs](https://help.github.com/articles/fork-a-repo/))
2. Clone the fork ([Cloning A Repository @ GitHub docs](https://help.github.com/articles/cloning-a-repository/))
3. You will need a suffient credentials to create sns and sqs resources. See [this](https://aws.amazon.com/blogs/developer/referencing-credentials-using-profiles/) for setting up an aws profile on your local machine. By default the [FallbackCredentialsFactory](https://github.com/aws/aws-sdk-net/blob/master/sdk/src/Core/Amazon.Runtime/Credentials/FallbackCredentialsFactory.cs) is used for finding credentials to run the tests and the example.
4. Open solution [Rebus.AwsSnsAndSqs](Rebus.AwsSnsAndSqs.sln)
5. Push your local changes to your fork ([Pushing To A Remote @ GitHub docs](https://help.github.com/articles/pushing-to-a-remote/))
6. Send me a pull request ([Using Pull Requests @ GitHub docs](https://help.github.com/articles/using-pull-requests/))

When this is done, the changes become visible. They can then be reviewed and discussed.

If additional changes are pushed to the fork during this process, the changes become immediately available in the pull request.

All PRs are accepted by the act of being merged in.

## Versioning
Version numbers are set by [build.cake](build.cake), run by the [GitHub Actions workflow](.github/workflows/dotnet.yml). Builds of `master` are pushed to nuget.org. The `publish` job pushes them with [NuGet trusted publishing](https://learn.microsoft.com/nuget/nuget-org/trusted-publishing): it swaps the run's GitHub OIDC token for a one-hour API key, so there is no long-lived key to rotate. Setup (one time):
- nuget.org trusted-publishing policy: owner `P47Phoenix`, repository `Rebus.AwsSnsAndSqs`, workflow file `dotnet.yml`, environment `nuget-publish`.
- GitHub environment `nuget-publish`, with deployment branches limited to `master`.
- Repository variable `NUGET_USER` = the nuget.org profile name (not the email address).

`build.cake`'s `Push` task is kept for manual publishing with an API key (`NUGET_API_KEY`); CI stops at `Pack`.

### CI reports and releases
The workflow's jobs:
- `build`: Cake `Pack` (build, test with coverage, pack). Uploads the `test-results` (trx + cobertura) and `package` artifacts.
- `perf`, in parallel with `build`: Cake `Perf` against LocalStack. Pull requests get a quick pass (30 s per message size, "Performance"), master the full load test (300 s per size, "Load test", ~25-35 min). Publishing is capped at 1000 messages in flight (`perf-max-in-flight`) because LocalStack delivers SNS to SQS far slower than it accepts publishes. Informational only: it never blocks a merge or a release.
- `report`: Cake `Report` turns the trx, the coverage and `perf.md` into `reports/summary.md`. That file is the job summary, the sticky "CI report" comment on pull requests from this repository (updated on every push), and the release notes. The `reports` artifact also has the coverage HTML (`reports/coverage/index.html`) and `tag-message.txt`.
- `publish` (master only): pushes to nuget.org as soon as `build` passes, without waiting for the load test.
- `release` (master only, after a successful publish): creates the annotated tag `v<version>`, whose message holds the test, coverage and load-test one-liners, and a GitHub Release with the report as notes plus the `.nupkg`, `.snupkg`, `test-results.trx`, `coverage.cobertura.xml`, `coverage-html.zip` and `perf.md`. A tag therefore always means "on nuget.org".
- If `report` or `release` fails or the run is cancelled after `publish`, the version is on nuget.org without a tag or release: use "Re-run failed jobs" on that run. `release` is safe to re-run (an existing tag is kept, an existing release gets its assets re-uploaded and is published).

Locally (with LocalStack running, see below): `dotnet cake --target=Test`, `dotnet cake --target=Perf --perf-duration=10 --perf-max-in-flight=1000`, then `dotnet cake --target=Report` and open `reports/summary.md`.

We are using (semantic versioning)[https://semver.org/#semantic-versioning-200]

Given a version number MAJOR.MINOR.PATCH, increment the:

1. MAJOR version when you make incompatible API changes,
2. MINOR version when you add functionality in a backwards-compatible manner, and
3. PATCH version when you make backwards-compatible bug fixes. (The build will set this based on the build number for the branch)
Additional labels we be applied based on the source branch.

The Major version should match the major version of rebus being used.

## Testing changes
Testing is done using NUnit with Rebus.Tests.Contracts providing supporting mocks, fakes and transport contract tests.

You need the .NET 10 SDK. Most tests are integration tests: they need SQS and SNS.

### Test tiers

| Tier | Category | Needs | Runs in |
|---|---|---|---|
| 1, unit | `[Category(Category.Unit)]` | nothing: no Docker, no network, no credentials | Cake `Test` first, in its own process with the AWS variables removed (`test-results-unit/`) |
| 2, integration | `Category.AmazonSqs` (LocalStack) or `Category.Integration` (in-memory bus) | LocalStack for `AmazonSqs` | Cake `Test` full run (`test-results/`) |
| 3, real AWS | same tests, `AWS_ENDPOINT_URL` unset | AWS credentials | manually only |

Tests that change the process environment carry both `Category.Unit` and `Category.ProcessEnv`. They run in the unit tier only, because the full run uses `Category!=ProcessEnv`. Cake `CoverageTable` writes `test-results-unit/coverage-per-file.md`, the per-file line coverage of the full run and of the unit tier (also in the CI job summary).

Tier 1 needs no Docker and no credentials. Run it from the repo root in a fresh shell:

```bash
# bash (Linux/macOS)
env -u AWS_ENDPOINT_URL -u AWS_ACCESS_KEY_ID -u AWS_SECRET_ACCESS_KEY -u AWS_PROFILE AWS_EC2_METADATA_DISABLED=true dotnet test Rebus.AwsSnsAndSqsTests/Rebus.AwsSnsAndSqsTests.csproj -c Release --filter "Category=Unit" --settings coverage.runsettings --collect:"XPlat Code Coverage"
```

```powershell
# PowerShell (edits the session environment, so use a fresh shell)
'AWS_ENDPOINT_URL','AWS_ACCESS_KEY_ID','AWS_SECRET_ACCESS_KEY','AWS_PROFILE' | ForEach-Object { Remove-Item "Env:$_" -ErrorAction SilentlyContinue }; $env:AWS_EC2_METADATA_DISABLED='true'; dotnet test Rebus.AwsSnsAndSqsTests/Rebus.AwsSnsAndSqsTests.csproj -c Release --filter "Category=Unit" --settings coverage.runsettings --collect:"XPlat Code Coverage"
```

`dotnet cake --target=Test` runs the same unit tier on any OS, with the variables removed in-process, and then the full run, which needs LocalStack.

### Against LocalStack (what CI does)

```bash
docker run -d --rm --name localstack -p 4566:4566 -e SERVICES=sqs,sns -e SQS_ENDPOINT_STRATEGY=path -e LOCALSTACK_HOST=localhost:4566 localstack/localstack:4.4

# bash
export AWS_ENDPOINT_URL=http://localhost:4566 AWS_ACCESS_KEY_ID=test AWS_SECRET_ACCESS_KEY=test
# PowerShell
$env:AWS_ENDPOINT_URL="http://localhost:4566"; $env:AWS_ACCESS_KEY_ID="test"; $env:AWS_SECRET_ACCESS_KEY="test"

# Category!=ProcessEnv: environment-mutating tests run only in the isolated unit tier (Tier-1 command above)
dotnet test Rebus.AwsSnsAndSqsTests --filter "Category!=ProcessEnv"
```

### Against real AWS

Leave `AWS_ENDPOINT_URL` unset and provide credentials through a profile or environment variables (see the Quick Start). The tests create queues and topics in us-west-2.

To run the whole pipeline (build, test, pack) locally: `dotnet tool install -g Cake.Tool` then `dotnet cake`.

Example test
```csharp
using System;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using Rebus.Activation;
using Rebus.AwsSnsAndSqs.Config;
using Rebus.Config;
using Rebus.Routing.TypeBased;
using Rebus.Tests.Contracts;
using Rebus.Tests.Contracts.Extensions;

#pragma warning disable 1998

namespace Rebus.AwsSnsAndSqsTests
{
    [TestFixture, Category(Category.AmazonSqs)]
    public class SnsAndSqsPubSubTest : FixtureBase
    {
        readonly string _publisherQueueName = TestConfig.GetName("publisher");
        readonly string _subscriber1QueueName = TestConfig.GetName("sub1");
        readonly string _subscriber2QueueName = TestConfig.GetName("sub2");
        BuiltinHandlerActivator _publisher;

        protected override void SetUp()
        {
            _publisher = GetBus(_publisherQueueName);
        }

        [Test]
        public async Task PubSubTest()
        {
            var sub1GotEvent = new ManualResetEvent(false);
            var sub2GotEvent = new ManualResetEvent(false);

            var sub1 = GetBus(_subscriber1QueueName, async str =>
            {
                if (str == "weehoo!!")
                {
                    sub1GotEvent.Set();
                }
            });

            var sub2 = GetBus(_subscriber2QueueName, async str =>
            {
                if (str == "weehoo!!")
                {
                    sub2GotEvent.Set();
                }
            });

            await sub1.Bus.Subscribe<string>();
            await sub2.Bus.Subscribe<string>();

            await _publisher.Bus.Publish("weehoo!!");

            sub1GotEvent.WaitOrDie(TimeSpan.FromSeconds(30));
            sub2GotEvent.WaitOrDie(TimeSpan.FromSeconds(30));
        }

        BuiltinHandlerActivator GetBus(string queueName, Func<string, Task> handlerMethod = null)
        {
            var activator = Using(new BuiltinHandlerActivator());

            if (handlerMethod != null)
            {
                activator.Handle(handlerMethod);
            }

            Configure.With(activator)
                .Transport(t =>
                {
                    t.UseAmazonSnsAndSqs(workerQueueAddress: queueName);
                })
                .Routing(r => r.TypeBased().Map<string>(queueName))
                .Start();

            return activator;
        }
    }
}
```
## C# Standards 
Not all the existing code keeps to the standard. Much of the library was ported from the [Rebus.AmazonSQS](https://github.com/rebus-org/Rebus.AmazonSQS) repository and will be refactored over time.

### Private members
All private member variables should be preceded with an underscore then camel casing and placed at the top of the class

_Example_
```csharp
private string _myString;
```

Avoid using private methods

### Types, Methods, Constants and Properties
Use Pascal Casing
```csharp
public class MyClass{}
public string MyMethod(){}
public string MyProperty{ get; set; }
public const string MyConstant = "constantly this";
```

Avoid methods with more than 200 lines of code

Avoid methods with more than 5 arguments. Use structures for passing multiple arguments

Do not manually edit machine generated code

Avoid comments that explain the obvious. Code should be self explanatory with readable and descriptive method and variable names.

Mark public and protected methods as virtual.

Do not provide public or protected member variables use Properties instead.

Avoid using private methods

Avoid methods with a cyclomatic complexity of greater than 12

Prefer using statements over fully qualified names

Avoid Fully Qualified Names
```csharp
//Avoid
Vin.Engine.Engagement.Calculation.PaymentCalculator calculator = new Vin.Engine.Engagement.Calculation.PaymentCalculator();
  
//Correct
using Vin.Engine.Calculation.PaymentCalculator;
public class MyClass
{
    PaymentCalculator calculator = new PaymentCalculator();
}
```

### Local Variables and arguments

Use Camel Casing
```csharp
int myNumber = 0;
```
### Interfaces
Interfaces Begin with the letter I
```csharp
public interface IMyInterface
{}
```
Avoid Interfaces with one Method try to have 3 - 5 methods per interface no more than 20, but 12 is probably the practical limit. 

### Attributes, Exceptions, Base Classes
Suffixed with the word Attribute, Exception, Base

Properly Suffix your classes
```csharp
public class MyAttribute : System.Attribute{}
public class MyException : System.Exception{}
public abstract class MyClassBase {}
```

### Generics
Use capital letters for types. Reserve suffixing type when dealing with .NET type Type

```csharp
//Avoid
public class LinkedList<KeyType,DataType>
{}
//Correct
public class LinkedList<T,K>
{}
```
Files
One class per file.  Do not put multiple classes in the same file. 

Avoid files with more than 500 lines of code excluding machine generated code

### Var Keyword
Only use var when the  right side of the assignment clearly indicates the type of variable.

Do not assign method return types or complex expressions into a var variable, with the exception of LINQ projections that result in an anonymous type.

Use the var keyword appropriately
```csharp
//Avoid
var myVariable = DoSomething();
//Correct
var name = EmployeeName;
```
### Lambda Expressions
Mimic the code layout of a regular method. Omit the variable type and rely on type inference, yet use parenthesis

Format Lambda's appropriately
```csharp
delegate void SomeDelegate(string someString);
  
SomeDelegate someDelegate = (name)
                            {
                                Trace.WriteLine(name);
                            }
```
### Ternary
Do not nest ternary operations

```csharp
//Avoid
int something = (value) ? someThing : (someOtherValue) ? someOtherThing : yetAnotherThing;
```
