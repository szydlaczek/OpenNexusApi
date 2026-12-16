storage=/var/lib/rancher/k3s/storage
if $rehearsal; then storage=$state_disk; fi
available=$(awk '/MemAvailable:/ {print $2}' /proc/meminfo)
echo "Available memory $available KiB. Required free KiB for local-path 12582912, state 1048576."
df -Pk "$storage" "$state_disk"
[[ $(nproc) -ge 2 && $available -ge 3145728 ]] || {
    echo "Need 2 CPUs and 3145728 KiB available before startup. Found $available KiB." >&2
    exit 1
}
[[ $(df -Pk "$storage" | awk 'END {print $4}') -ge 12582912 ]]
[[ $(df -Pk "$state_disk" | awk 'END {print $4}') -ge 1048576 ]]
echo "Resource and storage checks passed"
