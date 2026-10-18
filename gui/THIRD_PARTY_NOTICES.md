# Third-party notices

Zapret Control Center is a graphical companion for
[Flowseal/zapret-discord-youtube](https://github.com/Flowseal/zapret-discord-youtube).
The GUI source does not include `winws`, WinDivert, Flowseal strategy files, domain lists,
or the `tg-ws-proxy` executable.

When the GUI is distributed together with the Flowseal package, the licenses and notices
shipped by that package remain applicable. In particular:

- [Flowseal/zapret-discord-youtube](https://github.com/Flowseal/zapret-discord-youtube)
  is distributed under the MIT License and retains the copyright notices of Flowseal and
  bol-van.
- [bol-van/zapret](https://github.com/bol-van/zapret) is distributed under the MIT License.
- [WinDivert](https://github.com/basil00/WinDivert) is offered under LGPLv3 or GPLv2,
  as described in the upstream package license.
  Its unmodified license is also included in `engine/scope/WinDivert-LICENSE.txt`.
- The optional first-party `zapret-scope.exe` process-selection companion is MIT
  licensed. Its complete source, build scripts, tests and license are included in
  `engine/scope/`; it dynamically uses the existing unmodified WinDivert DLL.
- `cygwin1.dll` is distributed by the Flowseal package under the Cygwin licensing
  terms, including the GNU LGPL and the Cygwin linking exception. See
  [Cygwin Licensing Terms](https://cygwin.com/licensing.html).
- The self-contained GUI bundles the [.NET runtime](https://github.com/dotnet/runtime),
  distributed under the MIT License together with its third-party notices.
- [WPF UI 4.3.0](https://github.com/lepoco/wpfui) is distributed under the MIT License.
  Its license and third-party notices are included in `licenses/`.
- The native WPF loading indicators adapt [SVG Spinners](https://github.com/n3r4zzurr0/svg-spinners)
  by Utkarsh Verma, distributed under the MIT License. The license is included in
  `licenses/SvgSpinners-LICENSE.txt` and embedded in the GUI assembly.
- [Flowseal/tg-ws-proxy](https://github.com/Flowseal/tg-ws-proxy) is an optional,
  separately distributed utility and is not bundled here.
