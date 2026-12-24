# Changing an imported GitHub project

CodingAssistant can read a public GitHub commit today. It cannot change one, and this page does not
open that door. It says what a change would have to look like, so the next person does not have to
work it out from scratch.

**Update, 2026-12-23:** the owner approved local patches for GitHub projects, never a push, and building
one allowed version in Docker with packages from two sites. That part is built, see
[repository runs](qualification/REPOSITORY_RUNS.md). It replaces the two sections on Docker and package
downloads below for that version only.

**Update, 2026-12-23, proposals:** the owner can describe a change on the Code guide page, and a local model proposes it.

- The model first chooses up to 5 files, then gives search and replace blocks. Each old text must be in the file exactly once. The result is a real patch, so the limit on whole files below does not apply to it.
- Paths that start with `.git`, lock files and package source settings cannot be changed. Text that a reader cannot see is refused.
- The import stays as it is. The owner reads the edits and downloads a patch that `git apply` takes. Nothing is pushed.
- A proposal is **not built or tested**. Running changed code needs its own decision by the owner.

Tried on LessonForge `dea240c1` with `qwen2.5-coder:14b`: three requests gave patches that fit, one of them only at the second try.
One of the three uses a field that does not exist, so it would not compile. Only a build and the tests can show that.

## The shape of a change

A bug fix or a small feature on an imported project would go through the path the application
already has for its own generated source, with the imported commit standing in for the plan's
starting point:

1. **Import the exact commit** (already built). The owner pastes a public URL and the exact
   40-character commit. The import is read-only evidence; nothing is built or run.
2. **Understand it** (the project guide — see the run document for what exists). The guide names
   files and lines and checks they exist in that commit.
3. **Describe the change** as a specification and a plan, approved by the owner exactly as today.
   The approval binds the plan to that one commit, so the change can never be replayed against a
   different revision of the repository.
4. **Generate a patch, not a repository.** A local model writes the *changed files only*, into a
   separate working copy of the imported commit. The owner's own repositories are never touched,
   and nothing is pushed anywhere.
5. **Review it** with the Lead and QA reviews that already exist, against the imported commit as
   context and the patch as the subject.
6. **Hand the patch to the owner** as a download. The owner applies it, or does not. CodingAssistant
   never has a Git remote, a credential or a push.

## How it fits the current limits

The generated-source rules in `EngineeringSourceFile` are the binding constraint:

| Limit | Value | What it means for a patch |
|---|---|---|
| `MaxDistinctFiles` | 12 | A change may touch at most 12 files. |
| `MaxFileCharacters` | 16,000 | Each **whole changed file** must fit in 16,000 characters, because the application saves whole files, not diffs. |
| `MaxTotalCharacters` | 120,000 | All changed files together must fit in 120,000 characters. |

The import's own limits are separate and larger: at most 4 commits per project, 750 indexed files,
16 MiB of archive, 192 KiB per file.

The consequence is sharp and worth saying plainly: **most real repositories have files larger than
16,000 characters.** A change to such a file cannot be expressed at all today, because the
application has no concept of a patch — only of a complete saved file. So the honest scope of a
first version is: small files, few of them, in a project whose source files are short. Anything
wider needs one of two decisions from the owner:

- **Raise the per-file limit**, which raises what a single model answer must produce correctly and
  what a reviewer must read; or
- **Add a real patch representation** (a bounded, validated unified diff with an exact pre-image
  hash per file), which is the better answer and the larger piece of work. It would also let a
  change touch a long file by changing a few lines of it.

## What needs Docker first

Nothing above requires Docker, because nothing above runs the code. The moment the owner wants to
know whether a patch *works*, Docker is required, and so is the whole execution gate:

- A qualified runtime profile with `ExecutableViaRegistry` true, which is false for every profile
  today and is an owner decision.
- The #76 execution adapter qualified against **generated** source, positive and negative, on the
  owner's Windows sandbox. This is the outstanding engineering named in
  [execution promotion requirements](EXECUTION_PROMOTION_REQUIREMENTS.md).
- The ten adversarial cases passing against today's Docker, on this machine.

Until all three hold, a patch is reviewed by reading it, and is reported as not built and not run.

## What needs package downloads first

Any project with dependencies cannot even be built in a sandbox without them, and
[ARCHITECTURE_EXTENSION_A1](ARCHITECTURE_EXTENSION_A1.md) forbids network access during generate,
build and test. Dependency acquisition would have to be a separate, trusted, reviewed operation
that fills an offline cache with exact lockfiles and hashes, with the owner's explicit permission
and a licence and security inspection. A model-generated install script gets no network, ever.

So the order is: patches for dependency-free projects first, reviewed by reading; then Docker for
hand-written samples; then the execution adapter; then, and only then, a dependency cache.
