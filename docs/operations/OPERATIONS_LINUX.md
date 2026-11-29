# Kubuntu / Ubuntu — Dell setup and M0 validation

Commands in this document are instructions for the owner; ChatGPT has not executed them on the Dell.

## Read-only inventory

From the repository root, run:
```bash
cat /etc/os-release
python3 --version
git --version
dotnet --version
node --version
npm --version
ollama --version
ollama list
python3 -m unittest discover -s tests -v
python3 tools/m0/preflight.py --model qwen3.5:4b
```

A missing executable reports `command not found`; that's useful diagnostic information. Inventory is written to ignored `artifacts/m0/inventory.json`; do not commit it.

## If .NET 10 SDK is absent

First check the package candidate (read only):
```bash
apt-cache policy dotnet-sdk-10.0
```
If a compatible candidate is available:
```bash
sudo apt update
sudo apt install dotnet-sdk-10.0
dotnet --version
```
These commands modify system packages and require your Linux password. If no candidate exists, consult Microsoft documentation for the exact installed Ubuntu/Kubuntu release; do not add arbitrary outdated repositories.

## OpenCode

Consult the official OpenCode release and installation docs for the current supported Linux procedure. Inspect scripts before executing them. Confirm `opencode --version` and supported `run` arguments. OpenClaw isn't needed for M0 inventory/probes; defer Gateway services to M1.

## Ollama

Once your Qwen download finishes:
```bash
ollama list
ollama run qwen3.5:4b 'Give a one sentence greeting.'
python3 tools/m0/inference_probe.py --model qwen3.5:4b
```
The probe sends one tool-call request to Ollama and writes ignored evidence. It does not run shell commands on behalf of the model.

## Node / npm

Check `node --version` and `npm --version`. OpenClaw later needs a currently supported and patched Node version. Confirm against its documentation; distribution defaults may be too old.

## Stop before benchmark

Do not run `benchmark.py` as a normal, privileged or credential-bearing desktop user. It executes agent-generated shell commands and code. Read `docs/SECURITY.md`; only run in a verified disposable isolated environment.
 
## OpenCode model discovery (M0.3)

Once the other checks are green:

```bash
cd ~/CodingAssistant
git pull --ff-only
python3 tools/m0/opencode_probe.py --model qwen3.5:4b
```

Expected: `M0.3 DISCOVERY PASS` and five `PASS` checks. The probe only runs `opencode models` and reads Ollama's local metadata; it doesn't execute agent code. Its evidence remains under ignored `artifacts/m0/`. If blocked, inspect `opencode models` and share only its `ollama/` lines.

## Rootless isolation negative checks (M0.4)

After model discovery passes, follow [M0 isolation preflight](../milestones/m0/M0_ISOLATION.md) to install/configure **rootless** Podman if missing and verify `--network=none`, capability/privilege denial, read-only rootfs, and narrowly mounted disposable workspace. It does not launch OpenCode. Do not use `sudo podman run`.

## M0.5 local Ollama IPC bridge

Once M0.4 passed, run `cd ~/CodingAssistant && git pull --ff-only && python3 tools/m0/bridge_probe.py`. This test reuses the already-downloaded Python container, and does **not** execute OpenCode or generated code. See [M0.5 bridge details](../milestones/m0/M0_OLLAMA_BRIDGE.md). If `BRIDGE_ONLY` or `BLOCKED`, stop and provide its status; do not enable host networking to work around it.

## M0.6 model-pinned isolated inference

Once M0.5 passed, run:

```bash
cd ~/CodingAssistant && git pull --ff-only && python3 tools/m0/inference_transport_probe.py --model qwen3.5:4b
```

This runs a **fixed** single-prompt Ollama inference request, not OpenCode or generated code. It reuses the already-pulled Python image, retains `--network=none` and all M0.4 restrictions, and records ignored local evidence. See [M0.6 requirements](../milestones/m0/M0_PINNED_INFERENCE.md). Any `BLOCKED` result means stop; do not weaken container isolation.

## M0.7 offline toolchain image

Once M0.6 passed, build and verify the OpenCode/.NET/Node/Git image:

```bash
cd ~/CodingAssistant && git pull --ff-only && python3 tools/m0/runtime_image_probe.py --build
```

This explicitly downloads build dependencies but runs the toolchain offline in **rootless** Podman. It does not execute OpenCode prompts, generated code or model inference. See [M0.7](../milestones/m0/M0_OFFLINE_RUNTIME.md). `BLOCKED` means stop; don't run the agent unsandboxed.
