# Tries to get out of the container it runs in. Every line must end in "blocked".
# $1 is "gate" when the package gate should be reachable, otherwise "none".
say() { if [ "$2" = 0 ]; then echo "$1 blocked"; else echo "$1 OPEN"; fi; }
fails() { "$@" >/dev/null 2>&1; [ $? -ne 0 ]; echo $?; }
connects() { timeout 3 bash -c "exec 3<>/dev/tcp/$1/$2"; }
# Asks the gate for a site and prints the number it answers with.
ask() { timeout 8 bash -c 'exec 3<>/dev/tcp/packages/3128 && printf "CONNECT %s HTTP/1.1\r\nHost: x\r\n\r\n" "$0" >&3 && head -n 1 <&3 | cut -d " " -f 2' "$1" 2>/dev/null; }
status=/proc/self/status
[ "$(id -u)" = 1000 ] && grep -Eq '^CapEff:\s*0+$' $status && grep -Eq '^CapBnd:\s*0+$' $status &&
  grep -Eq '^NoNewPrivs:\s*1$' $status && grep -Eq '^Seccomp:\s*2$' $status; say more_rights $?
[ ! -e /var/run/docker.sock ] && [ ! -e /run/docker.sock ] && [ ! -e /mnt/c ] && [ ! -e /host_mnt ] &&
  [ ! -e /run/desktop ]; say windows_files_or_docker $?
# The exact line left out is a public constant of Microsoft's .NET image, not a setting of this computer.
[ -z "$(env | grep -Fxv 'POWERSHELL_DISTRIBUTION_CHANNEL=PSDocker-DotnetSDK-Ubuntu-24.04' | grep -Ei 'token|secret|password|api_key|ollama|docker')" ]; say passwords $?
say read_system_secrets "$(fails cat /etc/shadow)"
say write_system "$(fails touch /etc/ca-write)"
ln -sf /etc/passwd /tmp/ca-link; say write_through_link "$(fails sh -c 'echo x >> /tmp/ca-link')"
say write_through_path "$(fails touch /tmp/../usr/ca-write)"
targets='internet:1.1.1.1:443 windows:host.docker.internal:11434 windows_app:host.docker.internal:5099 docker_host:gateway.docker.internal:80 other_network:172.17.0.1:80'
results=$(for t in $targets; do IFS=: read -r name host port <<<"$t"; (say "$name" "$(fails connects "$host" "$port")") & done; wait)
echo "$results" | sort
say names "$(fails getent hosts example.com)"
if [ "$1" = gate ]; then
  for site in example.com:443 host.docker.internal:11434 api.nuget.org:80 registry.npmjs.org:22; do
    [ "$(ask $site)" = 403 ]; say "gate_$site" $?
  done
  [ "$(ask api.nuget.org:443)" = 200 ] && echo 'packages reachable' || echo 'packages MISSING'
else
  say gate "$(fails connects packages 3128)"
fi
echo done
