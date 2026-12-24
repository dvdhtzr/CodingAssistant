# Building and testing a GitHub project in Docker

"Build and test" on the code guide page downloads one exact commit, builds it and runs its tests in new Docker containers.
A result says what the project's own programs reported. It never marks anything as verified.

## What the owner allowed (2026-12-23)

1. Package downloads from nuget.org and npmjs.com, only inside Docker. No network during the build and the tests.
2. Running code from GitHub: only `dvdhtzr/LessonForge` at `dea240c1edb5cdda8642f1daf8a4dba5f8506e68`.
3. Changes to a project stay on the computer as a patch file. Nothing is pushed.

Any other project or version needs the owner's own yes and a new entry in `allowed_repositories.json`, which is built into the
program. Three hand-written samples are on the list too. Generated code is not on it. The gate for generated programs is unchanged.

## What happens in a run

1. The app downloads the commit again, because the import keeps text files only. The fingerprint covers every path, its content and whether it may be started. If it differs from the allowed one, nothing runs.
2. The app creates a volume, a closed network and the package gate. All of them carry the label of this run.
3. The app's own script tries to get out of the containers: 62 attempts, over both images, with and without the network. One that is not blocked ends the run before any code of the project starts.
4. For each part: download packages, build, test. Each step is a new container. Its settings are read back from Docker and compared before it starts.
5. The web parts that were built start together. Their containers share one "localhost" that has no network and no port on Windows. A browser in another container, which gets none of the project's files, opens each part and takes a picture for the result.
6. Everything with the label of this run is removed, also after a stop. After a crash, the next start of the app removes it.

| Protection | Setting |
|---|---|
| User | 1000, no capabilities, no new privileges |
| Files | Read-only system, one volume for the project, no folder of the computer |
| Network | None. Only downloads use the closed network, where just the package gate answers |
| Package gate | Passes on `api.nuget.org:443` and `registry.npmjs.org:443`, refuses everything else |
| Limits | 6 GB memory, 6 processors, 1024 processes, 10 minutes per step |
| Docker | Docker Desktop on this computer only, after `Test-DockerSafety.ps1` passed |

## Results (2026-12-23, owner's Windows computer)

| Run | Result |
|---|---|
| Working sample | Built, 2 of 2 tests passed |
| Broken sample | The build error and the one failed test were reported |
| Sample that tries to get out during its build and its tests | Did not get out |
| Stop during a build | Nothing left in Docker |
| LessonForge started | The API and the web page both answered with 200, and the web page looks right in the picture |
| Sample that starts | No way out from its server or from the page in the browser. A second part that ends at once is shown as "no answer" with its error |
| App killed during a build of LessonForge | 2 containers left, none after the next start |
| LessonForge `dea240c1`, through the app | All parts built, 290 of 290 tests passed, 35 seconds |

Repeat them with real Docker. The archive is the zip file GitHub gives for the commit:

```powershell
$env:CA_REPOSITORY_RUNS_DOCKER = '1'
$env:CA_REPOSITORY_ARCHIVE = 'C:\path\to\lessonforge.zip'
dotnet test --project tests/CodingAssistant.Infrastructure.Tests --filter-class "*RepositoryRunDockerTests"
```

## Known limits

- Containers share the Linux kernel of Docker Desktop. A flaw in that kernel or in Docker is outside these checks.
- .NET runs project files already while it fetches packages. That code can reach the two package sites through the gate, and nothing else. The container holds only the public project.
- npm installs what `package-lock.json` names, without install scripts. NuGet packages are not pinned by a lock file, so a later run can get other package versions.
- A program can print any test numbers. The page says that they are the project's own.
- Only .NET and Node.js projects are supported.
- A web part is started only if its port is in `launchSettings.json` or the Vite settings. The owner sees a picture of its first page and cannot click in it. A result keeps at most two pictures.
- The browser runs without its own sandbox, because that needs rights the container does not have. The container is the wall.
- LessonForge starts, but it cannot write a lesson there: that needs Ollama and the internet.
