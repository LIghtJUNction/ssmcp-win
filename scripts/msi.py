"""Author a per-user MSI from the complete Windows publish output."""
import argparse
from pathlib import Path
import re
import uuid
import xml.etree.ElementTree as ET

WIX = "http://wixtoolset.org/schemas/v4/wxs"
NETFX = "http://wixtoolset.org/schemas/v4/wxs/netfx"
UTIL = "http://wixtoolset.org/schemas/v4/wxs/util"
ET.register_namespace("", WIX)
ET.register_namespace("netfx", NETFX)
ET.register_namespace("util", UTIL)
DESKTOP_RUNTIME_URL = "https://dotnet.microsoft.com/download/dotnet/11.0"
DESKTOP_RUNTIME_REQUIRED = 'NOT Installed AND SSMCP_DESKTOP_RUNTIME <> "0"'
UPGRADE_CODE = uuid.UUID("39b9320d-c77a-4dc8-a1a1-42a679b902f1")
KEY = r"Software\LIghtJUNction\SSMCP Desktop\Installer"


def node(parent, tag, **attrs):
    return ET.SubElement(parent, f"{{{WIX}}}{tag}", attrs)


def code(kind, relative):
    return str(uuid.uuid5(UPGRADE_CODE, f"{kind}:{relative.casefold()}"))


def ident(kind, relative):
    return f"{kind}_{code(kind, relative).replace('-', '')}"


def make_source(payload, version, flavor="full"):
    if not re.fullmatch(r"(?:0|[1-9][0-9]*)\.(?:0|[1-9][0-9]*)\.(?:0|[1-9][0-9]*)", version):
        raise ValueError("MSI version must be numeric major.minor.build")
    if any(int(value) > bound for value, bound in zip(version.split("."), (255, 255, 65535))):
        raise ValueError("MSI version is outside Windows Installer limits")
    if flavor not in ("full", "light"):
        raise ValueError("Invalid MSI flavor")
    payload = payload.resolve()
    for required in ("SSMCP.exe", "SSMCP.dll", "cli/ssmcp.exe", "cli-source.json"):
        if not (payload / required).is_file():
            raise ValueError(f"Missing publish output: {required}")
    root = ET.Element(f"{{{WIX}}}Wix")
    name = "SSMCP for Windows (Light)" if flavor == "light" else "SSMCP for Windows"
    product_key = f"{version}-light" if flavor == "light" else version
    package = node(root, "Package", Name=name, Manufacturer="LIghtJUNction",
                   Version=version, Language="1033", Scope="perUser", InstallerVersion="500",
                   UpgradeCode=str(UPGRADE_CODE), ProductCode=code("product", product_key),
                   Compressed="yes")
    node(package, "MajorUpgrade", Schedule="afterInstallInitialize",
         DowngradeErrorMessage="A newer version of SSMCP for Windows is already installed.")
    same = node(package, "Upgrade", Id=str(UPGRADE_CODE))
    node(same, "UpgradeVersion", Minimum=version, Maximum=version,
         IncludeMinimum="yes", IncludeMaximum="yes", OnlyDetect="yes",
         Property="SSMCP_SAME_VERSION")
    node(package, "Launch", Condition="Installed OR NOT SSMCP_SAME_VERSION",
         Message="Another SSMCP package of the same version is installed. Uninstall it first to switch packages.")
    node(package, "EnsureTable", Id="ListBox")
    ET.SubElement(package, f"{{{UTIL}}}CloseApplication",
                  Id="CloseSsmcpGui", Target="SSMCP.exe",
                  CloseMessage="yes", EndSessionMessage="yes",
                  TerminateProcess="1", RebootPrompt="no", Timeout="5")
    ui = node(package, "UI")
    node(ui, "TextStyle", Id="SsmcpInstallerFont", FaceName="Segoe UI", Size="9")
    node(package, "Property", Id="DefaultUIFont", Value="SsmcpInstallerFont")
    node(package, "Property", Id="SSMCP_OPEN_AFTER_INSTALL", Value="1")
    node(package, "Property", Id="SSMCP_RM_OPTION", Value="UseRM")
    node(package, "CustomAction", Id="SsmcpOpenInstalledGui",
         BinaryRef="Wix4UtilCA_$(sys.BUILDARCHSHORT)", DllEntry="WixUnelevatedShellExec",
         Execute="immediate", Return="ignore")
    files_in_use = node(ui, "Dialog", Id="FilesInUse", Width="370", Height="270",
                        Title="SSMCP Setup", KeepModeless="yes")
    node(files_in_use, "Control", Id="Title", Type="Text", X="20", Y="15", Width="330", Height="16",
         Text="Files in Use")
    node(files_in_use, "Control", Id="Description", Type="Text", X="20", Y="34", Width="330", Height="26",
         Text="Some files that need to be updated are currently in use. Close the applications below and click Retry to continue.")
    node(files_in_use, "Control", Id="List", Type="ListBox", X="20", Y="64", Width="330", Height="156",
         Property="FileInUseProcess", Sorted="yes")
    retry = node(files_in_use, "Control", Id="Retry", Type="PushButton", X="178", Y="240",
                 Width="56", Height="18", Default="yes", Cancel="yes", Text="Retry")
    node(retry, "Publish", Event="EndDialog", Value="Retry", Condition="1")
    ignore = node(files_in_use, "Control", Id="Ignore", Type="PushButton", X="238", Y="240",
                  Width="56", Height="18", Text="Ignore")
    node(ignore, "Publish", Event="EndDialog", Value="Ignore", Condition="1")
    exit_btn = node(files_in_use, "Control", Id="Exit", Type="PushButton", X="298", Y="240",
                    Width="56", Height="18", Text="Exit")
    node(exit_btn, "Publish", Event="EndDialog", Value="Exit", Condition="1")
    rm_in_use = node(ui, "Dialog", Id="MsiRMFilesInUse", Width="370", Height="270",
                     Title="SSMCP Setup", KeepModeless="yes")
    node(rm_in_use, "Control", Id="Title", Type="Text", X="20", Y="15", Width="330", Height="16",
         Text="Files in Use")
    node(rm_in_use, "Control", Id="Description", Type="Text", X="20", Y="34", Width="330", Height="26",
         Text="The following applications are using files that need to be updated by this setup.")
    node(rm_in_use, "Control", Id="List", Type="ListBox", X="20", Y="62", Width="330", Height="114",
         Property="FileInUseProcess", Sorted="yes")
    rm_ctrl = node(rm_in_use, "Control", Id="ShutdownOption", Type="RadioButtonGroup", X="20", Y="182",
                   Width="330", Height="46", Property="SSMCP_RM_OPTION")
    rm_group = node(rm_ctrl, "RadioButtonGroup", Property="SSMCP_RM_OPTION")
    node(rm_group, "RadioButton", Value="UseRM", X="0", Y="0", Width="330", Height="18",
         Text="Close the applications and attempt to restart them.")
    node(rm_group, "RadioButton", Value="DontUseRM", X="0", Y="22", Width="330", Height="18",
         Text="Do not close applications. A reboot will be required.")
    rm_ok = node(rm_in_use, "Control", Id="OK", Type="PushButton", X="238", Y="240",
                 Width="56", Height="18", Default="yes", Text="OK")
    node(rm_ok, "Publish", Event="RMShutdownAndRestart", Value="0",
         Condition='SSMCP_RM_OPTION~="UseRM"', Order="1")
    node(rm_ok, "Publish", Event="EndDialog", Value="Return", Condition="1", Order="2")
    rm_cancel = node(rm_in_use, "Control", Id="Cancel", Type="PushButton", X="298", Y="240",
                     Width="56", Height="18", Cancel="yes", Text="Cancel")
    node(rm_cancel, "Publish", Event="EndDialog", Value="Exit", Condition="1")
    finish = node(ui, "Dialog", Id="SsmcpInstallSucceeded", Width="320", Height="132",
                  Title="SSMCP Setup Complete")
    node(finish, "Control", Id="Message", Type="Text", X="16", Y="16", Width="288", Height="32",
         Text="SSMCP for Windows is ready to use.")
    node(finish, "Control", Id="OpenApp", Type="CheckBox", X="16", Y="63",
         Width="220", Height="16", Property="SSMCP_OPEN_AFTER_INSTALL",
         CheckBoxValue="1", Text="Open SSMCP")
    done = node(finish, "Control", Id="Finish", Type="PushButton", X="247", Y="102",
                Width="57", Height="18", Default="yes", Text="Finish")
    open_app = 'SSMCP_OPEN_AFTER_INSTALL = "1" AND NOT Installed AND UILevel = 5'
    node(done, "Publish", Property="WixUnelevatedShellExecTarget",
         Value=f"[#{ident('payload', 'SSMCP.exe')}]", Condition=open_app, Order="1")
    node(done, "Publish", Event="DoAction", Value="SsmcpOpenInstalledGui",
         Condition=open_app, Order="2")
    node(done, "Publish", Event="EndDialog", Value="Return", Condition="1", Order="3")
    ui_sequence = node(package, "InstallUISequence")
    node(ui_sequence, "Show", Dialog="SsmcpInstallSucceeded", OnExit="success",
         Condition="UILevel = 5 AND NOT Installed")
    if flavor == "light":
        ET.SubElement(package, f"{{{NETFX}}}DotNetCompatibilityCheck",
                      Id="DesktopRuntimeX64", Property="SSMCP_DESKTOP_RUNTIME",
                      Platform="x64", RuntimeType="desktop", Version="11.0.0",
                      RollForward="minor")
        node(package, "Launch", Condition=f"NOT ({DESKTOP_RUNTIME_REQUIRED})",
             Message=f"SSMCP Light requires Microsoft .NET 11 Desktop Runtime (x64). "
                     f"Download it from {DESKTOP_RUNTIME_URL} or use the full SSMCP installer.")
        dialog = node(ui, "Dialog", Id="SsmcpDesktopRuntimeMissing", Width="320", Height="132",
                      Title="SSMCP Light Setup")
        node(dialog, "Control", Id="Message", Type="Text", X="16", Y="16", Width="288", Height="42",
             Text="SSMCP Light requires Microsoft .NET 11 Desktop Runtime (x64). "
                  "Install it and reopen this installer, or use the full SSMCP installer.")
        node(dialog, "Control", Id="Download", Type="Hyperlink", X="16", Y="63",
             Width="288", Height="16", TabSkip="no",
             Text=f'<a href="{DESKTOP_RUNTIME_URL}">Open official Microsoft download page</a>')
        close = node(dialog, "Control", Id="Close", Type="PushButton", X="247", Y="102",
                     Width="57", Height="18", Default="yes", Cancel="yes", Text="Close")
        node(close, "Publish", Event="EndDialog", Value="Exit", Condition="1")
        node(ui_sequence, "Show", Dialog="SsmcpDesktopRuntimeMissing",
             OnExit="error", Condition=f"UILevel = 5 AND SSMCP_DESKTOP_RUNTIME AND ({DESKTOP_RUNTIME_REQUIRED})")
    node(package, "MediaTemplate", EmbedCab="yes", CompressionLevel="high")
    local = node(package, "StandardDirectory", Id="LocalAppDataFolder")
    dirs = {".": node(local, "Directory", Id="INSTALLFOLDER", Name="SSMCP Desktop")}
    programs = node(package, "StandardDirectory", Id="ProgramMenuFolder")
    feature = node(package, "Feature", Id="Desktop", Title="SSMCP for Windows", Level="1")

    def component(directory, kind, relative):
        name = ident(kind, relative)
        entry = node(directory, "Component", Id=name, Guid=code(kind, relative), Bitness="always64")
        node(entry, "RegistryValue", Root="HKCU", Key=KEY, Name=name,
             Type="integer", Value="1", KeyPath="yes")
        node(feature, "ComponentRef", Id=name)
        return entry

    def folder(relative):
        key = relative.as_posix()
        if key not in dirs:
            dirs[key] = node(folder(relative.parent), "Directory", Id=ident("dir", key), Name=relative.name)
        return dirs[key]

    seen = set()
    for path in sorted(payload.rglob("*"), key=lambda p: (p.as_posix().casefold(), p.as_posix())):
        if path.is_symlink():
            raise ValueError(f"Do not package symlinks: {path}")
        if not path.is_file():
            continue
        relative = path.relative_to(payload)
        key = relative.as_posix()
        if key.casefold() in seen:
            raise ValueError(f"Case-insensitive duplicate payload path: {key}")
        seen.add(key.casefold())
        entry = component(folder(relative.parent), "file", key)
        if key.casefold() == "ssmcp.exe":
            node(entry, "RegistryValue", Root="HKCU", Key=KEY, Name="PackageFlavor",
                 Type="string", Value=flavor)
        node(entry, "File", Id=ident("payload", key), Source=str(path), Name=path.name)

    for relative, directory in dirs.items():
        cleanup = component(directory, "folder", relative)
        node(cleanup, "RemoveFolder", Id=ident("remove", relative), On="uninstall")
    shortcut = component(programs, "shortcut", "SSMCP")
    node(shortcut, "Shortcut", Id="StartMenuShortcut", Name="SSMCP",
         Target=f"[#{ident('payload', 'SSMCP.exe')}]", WorkingDirectory="INSTALLFOLDER")
    cli_path = component(dirs["."], "env", "cli_path")
    node(cli_path, "Environment", Id="SsmcpCliPath", Name="PATH",
         Value="[INSTALLFOLDER]cli", Permanent="no", Part="last",
         Action="set", System="no")
    ET.indent(root)
    return ET.ElementTree(root)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("payload", type=Path)
    parser.add_argument("version")
    parser.add_argument("output", type=Path)
    parser.add_argument("--flavor", choices=["full", "light"], default="full")
    args = parser.parse_args()
    make_source(args.payload, args.version, args.flavor).write(args.output, encoding="utf-8", xml_declaration=True)
