# InoProShop V1.10.0.3 (Inovance)

[Русская версия](INOPROSHOP_V1.10.0.3.ru.md)

**InoProShop** is Inovance's programming and configuration environment for medium PLCs such as the AM, AC and AP families. It is based on CODESYS V3.5 SP11 and supports IEC 61131-3 languages including LD, ST, SFC and CFC. **V1.10.0.3** is the InoProShop release against which this MCP server is validated (see [Requirements](../README.md#requirements) and [VALIDATION.md](../VALIDATION.md)).

> This page is an unofficial English summary of Inovance's Chinese release notes and software upgrade guide. The vendor documents are authoritative. Inovance distributes the PDFs inside the official installer archive; they are not redistributed in this repository.

## At a glance

| Item | Value |
|---|---|
| Vendor | Inovance (Shenzhen Inovance Technology Co., Ltd., 汇川技术) |
| Product | InoProShop — medium PLC programming and configuration software |
| Version | **V1.10.0.3** (IDE profile: `InoProShop(V1.10.0.3)`) |
| Official release date | 2026-08-14 on the Inovance download portal; the revision record inside the release notes is dated 2026-08-11 |
| Platform | CODESYS V3.5 SP11 (compiler 3.5.11.x; the vendor upgrade guide recommends 3.5.11.70 or newer) |
| Full package | `InoProShop中型PLC后台编程软件完整包V1.10.0.3+软件升级策略-PC中英文版` (PC, Chinese/English), 1,596,122,851 bytes |
| Installer | `InoProShop(V1.10.0.3).exe`, 1,481,459,480 bytes |
| Optional patch | PAC device patch `InoProShop中型PLC后台编程软件V1.10.0.3PAC设备补丁包`, version `V1.10.0.3.LPAC_01`, dated 2026-11-12, `.inopkg` 173,224,664 bytes |
| Validation in this repository | InoProShop 1.10.0.3 / CODESYS V3.5 SP11, English UI, Inovance AM521 controller; IronPython 2.7.7 is bundled with the IDE |

## Official changelog for V1.10.0.3

The changelog below is translated from the official `InoProShop(V1.10.0.3)更新说明.pdf` (PDF title: *InoProShop 版本发布说明*, 34 pages, dated 2026-08-14).

### Revision record (section 1.1)

Entry for **1.10.0.3**, dated **2026-08-11**:

1. Full support for online editing and multi-user debugging.
2. Added program checks, including multiple-coil and POU multi-task-call error checks.

### Update content: V1.9.1.6.L02 → V1.10.0.3 (section 1.3)

#### Devices (设备)

1. Added the following device types: AM320-0808TP-A12, AM403-A00P16, STC500, AM521-0808TN, AM521-0808TN-JXS, AM522-0808TN-A10, AM763-A10, AM763-A20, AM763-A30, AM763-A40, AC702-RX, STC860-A, STC860-V, AC868-E01.

#### Project (工程)

1. Fixed "invalid handle" and "dictionary key is empty" pop-up errors that could occur while switching projects; this problem could cause a complete PLC download issue.
2. Fixed possible project data corruption that could prevent a project from opening.
3. Fixed frequent "invalid data packet" errors when the PLC load was high.
4. Improved data recovery when power is lost during a download, which could cause data corruption.

#### Online editing (在线编辑)

1. Supports online editing and debugging by up to 5 users; online modification performance improved by more than 45%.
2. Online editing and online modification can be used together.
3. Fixed cases where monitoring sometimes did not work during online editing.

#### LD

1. Improved the smoothness of online LD editing and fixed freezes that could occur after block editing.

#### ST

1. When flow control is disabled or enabled, the ST editor now refreshes in sync so the display stays consistent.

#### Watch table (监视表)

1. Supports pasting copied variable strings directly into the watch table for monitoring.
2. Fixed watch table failures when long-named variables were dragged into it.

#### Program check (程序检查)

1. Added program checking that reports errors for multiple coils and for POU calls from multiple tasks.
2. Added per-POU encryption.

#### Modules (模块)

1. Added support for the digital I/O modules GR20T-ECT-0016ETNM8, GR20T-ECT-0032ETNM8, GR20T-ECT-0808EMNM8 and GR20T-ECT-1616EMNM8.
2. Added support for the GL20-8TC-PIC and GL20-4LC-PID modules.
3. The local bus now supports the GL20-1DNS module.
4. Couplers no longer restrict the slot number or quantity of the GL20-2HC module.

#### Motion control (运动控制)

1. Adjusted the library scope of array out-of-bounds checks so that SMC_CNC library version 4.10 is excluded; this resolves CNC trajectory jitter caused by array out-of-bounds protection.
2. Inovance servo drives support absolute motor axes.

#### EIP library (EIP 库)

1. Fixed a PLC crash during online modification caused by the EIP tag library.

#### Other (其他)

1. Fixed tag communication being unable to read values starting from the second element of an FB array.
2. Improved cross-reference node query performance and node matching accuracy.
3. Added support for upgrading user programs over SFTP.
4. Fixed progress-bar freezes and crashes.

## Version description and environment

From section 1.2 of the official release notes:

- **Operating system:** Windows 7 or Windows 10; at least 4 GB of RAM is recommended; a 64-bit Chinese/English OS is strongly recommended (32-bit systems are not recommended, and the installer warns about them).
- **Installation:** follow the installation wizard. The default installation path is `C:\Inovance Control\InoProShop`; it can be changed during setup. Do not install different InoProShop versions into the same folder.
- **PLC models:** no new PLC models were added in V1.10.0.3. New device types and modules are listed in the changelog above. The release notes also contain the corresponding EtherCAT slave XML, CANopen EDS and PROFIBUS DP GSD version tables.
- **Project update:** opening an older project displays the "Project version information" window (unless the project is already up to date). You can update all items or only selected items, but ladder logic (LD) must be updated.

## Upgrade and firmware notes

From the official `软件升级策略.pdf` (software upgrade strategy, 7 pages) shipped in the same vendor archive:

- Full releases can coexist: a new full version can be installed without uninstalling the old one to test it first. Do not place different versions in the same folder.
- If the PLC runs stably over the long term, upgrading InoProShop and the PLC firmware is optional. For new projects or during commissioning, the vendor recommends upgrading the software, the project and the PLC firmware.
- When a project is upgraded, the vendor recommends compiler version **3.5.11.70 or newer**. Bus and instruction items are generally upgraded to the latest versions. A project upgrade usually prompts for a complete download, which stops the PLC.
- The vendor lists these minimum matching PLC firmware versions for InoProShop 1.10.0.3:

| PLC family | Minimum firmware |
|---|---|
| AM600 | 2.3.0.2 |
| AM401 | 2.3.0.2 |
| AM402 | 2.3.0.2 |
| AM403 | 2.3.0.2 |
| AC700 / AC800 / AM76X | 2.3.0.2 |
| AM3XX / AM5XX | 2.3.0.2 |

Device and library compatibility details refer to the separate vendor document *汇川中型 PLC 编程软件升级指导.pdf* (Inovance medium PLC programming software upgrade guide). The upgrade strategy PDF also covers AC700 high-speed I/O instructions, the HC_OmronUtils library and CNC instruction compatibility.

## Notes for this MCP server

- InoProShop is not bundled with this repository. Install it separately and pass the actual `--codesys-path`, `--codesys-profile` and `--workspace` values. The profile used for validation is `InoProShop(V1.10.0.3)`.
- An empty InoProShop main window is recognized by the configured profile title, for example `InoProShop(V1.10.0.3)`; see [Zero-click attach](AUTO_ATTACH.md).
- `connect_to_device` uses only `OnlineChangeOption.Keep`. InoProShop 1.10.x exposes only `Never`/`Try`/`Force`, so that tool returns `SAFE_LOGIN_UNAVAILABLE` without logging in or changing the device address; use the explicit download tools and the documented online workflow.
- If login to InoProShop 1.10.x hangs, do not repeat the command in the same session: restart the IDE/session and check the actual PLC state first. See the caveats in the main [README](../README.md#online-tool-semantics).
- The end-to-end scenarios exercised on this version are recorded in [VALIDATION.md](../VALIDATION.md).

## Sources and verification

Checked on **2027-01-02**.

**Official Inovance sources**

- Inovance download portal, query `inoproshop`: <https://www.inovance.com/portal/allResult?key=inoproshop>. The public download records list the full V1.10.0.3 package (released 2026-08-14) and the separate PAC device patch (2026-11-12). The records contain metadata only; the changelog and upgrade guide are bundled inside the package.
- Full package: `InoProShop中型PLC后台编程软件完整包V1.10.0.3+软件升级策略-PC中英文版.zip` → `InoProShop(V1.10.0.3).exe` and `软件升级说明文档.zip`.
- Release notes: `软件升级说明文档/InoProShop(V1.10.0.3)更新说明.pdf`, 34 pages, PDF title *InoProShop 版本发布说明*, document date 2026-08-14. This is the source of the changelog, version description and compatibility section above.
- Upgrade guide: `软件升级说明文档/软件升级策略.pdf`, 7 pages, effective 2022-08-30, with the V1.10.0.3 firmware table. This is the source of the upgrade and firmware notes above.
- Inovance corporate site: <https://www.inovance.com/>.
- Inovance's official forum announced the **V1.10.0.0** trial on 2025-12-23 (<https://forum.inoplanet.com/post/23706>), describing the 1.10 line's themes: online editing, multi-user collaboration, code security and early program-anomaly warnings. This is background for the 1.10 line, not a V1.10.0.3 changelog.
- Inovance *Medium PLC Programming Manual (Software Use)* (中型PLC编程手册（软件使用篇）): Chinese edition D00 dated 2026-11-02 and English edition B06 dated 2024-04-07, available from the Inovance download portal (<https://www.inovance.com/portal/allResult?key=%E4%B8%AD%E5%9E%8BPLC%E7%BC%96%E7%A8%8B%E6%89%8B%E5%86%8C>). The manual's troubleshooting examples record the InoProShop PLC device version as **3.5.11.10**.

**Availability note:** no dedicated official V1.10.0.3 announcement, separate online changelog, English release-notes page or published change list for the LPAC_01 patch was found. The public portal records expose only metadata (title, version, date, file name, size, download count). The PDFs embedded in the official package are the authoritative changelog and upgrade guide located for this version.

**Third-party corroboration**

- [lzyricardo/codesys-mcp-inoproshop](https://github.com/lzyricardo/codesys-mcp-inoproshop) reports end-to-end validation on InoProShop V1.10.0.3 and notes `ScriptEngine.plugin 3.5.11.10` and IronPython 2.7.7.
- [togoEvan/inoproshop-ld-native](https://github.com/togoEvan/inoproshop-ld-native) reports testing with InoProShop 1.10.0.3 and CODESYS V3.5 SP11.
- [DYQ-CC/InoProShop-CNC-Writing-Machine](https://github.com/DYQ-CC/InoProShop-CNC-Writing-Machine) lists InoProShop V1.10.0.3 with the CODESYS V3.5 SP11 kernel in its environment requirements.
- [MountainClimberJiwen/inoproshop-mcp](https://github.com/MountainClimberJiwen/inoproshop-mcp) uses the `InoProShop(V1.10.0.3)` profile and executable path in its configuration defaults and documentation.

**This repository**

- [VALIDATION.md](../VALIDATION.md) — live scenarios on InoProShop 1.10.0.3 / CODESYS 3.5 SP11.
- [docs/AUTO_ATTACH.md](AUTO_ATTACH.md) — attach automation tested on InoProShop 1.10.0.3 / CODESYS 3.5 SP11.
- [tools/InoProShopAttachAgent/README.md](../tools/InoProShopAttachAgent/README.md) — attach agent notes and UI automation for 1.10.0.3.

InoProShop and CODESYS are trademarks of their respective owners. This repository is an independent derivative work and is not affiliated with or endorsed by Inovance or CODESYS.
