# Application scope companion

Optional native companion for the bundled winws. The normal global mode still launches the
original winws directly. Selected-application mode starts `zapret-scope.exe`, which launches and
owns winws in a kill-on-close Windows job. It does not inject code or modify another application.
Its original code uses the MIT license; WinDivert retains its own unmodified license.

The companion asks that exact winws binary to export its packet filter with `--wf-save`, opens
a higher-priority NETWORK gate for that filter, and attributes TCP/UDP endpoints through Windows
owner-PID tables and full executable paths. No PID or reusable UDP-port cache is retained.
Only unambiguously selected live executables are sent down to winws. Unknown/ambiguous owners
pass unchanged below the engine; failure never selects all applications as a fallback.

Source/build: `build.ps1`, LLVM-MinGW x64 C compiler, pinned WinDivert v2.2.2 header with SHA-256
verification. Existing unmodified WinDivert DLL/driver and cygwin runtime stay with winws.
No external server, traffic content log, new driver, machine-wide service or DLL injection.
The GUI waits for a readiness message emitted only after WinDivert REFLECT confirms
that the owned engine actually opened a NETWORK handle between the two gate priorities.

Verification:
- `priority_probe.c`: selected packet reaches a middle NETWORK handler, unrelated packet skips it.
- `test_scope.c`: live IPv4/IPv6 TCP/UDP loopback connections from two different executable paths,
  with the production owner classifier. Both connections work; only selected payload reaches
  the simulated winws layer. Uses isolated ephemeral loopback ports, not external sites.
- Managed isolated tests validate normalization, case/order identity, empty selection rejection,
  path validation, missing-module refusal, native rule lifetime and unchanged global mode.
- `test_wrapper.ps1`: the actual adjacent winws binary exports its filter, starts with a
  loopback-only filter, confirms initialized handle readiness, passes a local UDP packet,
  and exits automatically when only its own wrapper parent is terminated.

Limits: this is a DPI-bypass routing feature, not a security sandbox, VPN, encryption layer or
anonymity mechanism. An inaccessible/unresolved process is left unchanged, so its bypass may not
work. Services and other launchers are not silently adopted. Existing selected apps may need to
reconnect after a configuration change. Do not combine overlapping WinDivert tools. GUI strategy
auto-picking currently uses its own HTTP probes and is offered in global mode, not app-only mode.

Primary references:
https://github.com/basil00/WinDivert/tree/v2.2.2
https://github.com/bol-van/zapret/blob/master/docs/windows.en.md
