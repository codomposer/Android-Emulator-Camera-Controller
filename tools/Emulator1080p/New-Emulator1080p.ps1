<#
.SYNOPSIS
    Creates a side-by-side Android SDK folder whose emulator offers centered 1920x1080 or 3840x2160 webcam frames.

.DESCRIPTION
    The stock Android Emulator (37.3.10, Windows x64) has two webcam limitations:

    1. It offers host webcams to Android at 1280x960 at most. The script replaces the optional
       1280x960 size with 1920x1080 (kExtraDimensions in camera-capture-windows.cpp).
       With -MaxWebcamSize 4K, it offers 3840x2160 instead, and 1920x1080 in place of 352x288.
    2. When it rotates and crops a webcam frame, for example while the device is in portrait,
       it crops from the top-left corner of the webcam image instead of its center
       (crop_x = crop_y = 0 in convert_to_i420, camera-format-converters.c). The script routes
       that ConvertToI420 call through a small stub that centers the crop.

    The script copies the installed emulator, patches the copied qemu-system-x86_64 binaries, and
    creates an SDK folder that links every other SDK component to the original installation.
    The original SDK is not changed. If the binaries do not match the expected code, the script
    stops before writing anything.

    Select the destination folder with Browse SDK in the controller, or point ANDROID_SDK_ROOT at it.
    Run the script again after an emulator update.

.PARAMETER MaxWebcamSize
    1080p (default) or 4K. The emulator offers the same sizes for every webcam, so use 4K only
    with a 4K webcam. The emulator scales a smaller webcam's image up to 4K.

.EXAMPLE
    .\tools\Emulator1080p\New-Emulator1080p.ps1 -Destination D:\Dev\Sdk1080p

.EXAMPLE
    .\tools\Emulator1080p\New-Emulator1080p.ps1 -Destination D:\Dev\Sdk4K -MaxWebcamSize 4K
#>
[CmdletBinding()]
param(
    [string]$SdkPath = (Join-Path $env:LOCALAPPDATA 'Android\Sdk'),
    [Parameter(Mandatory)][string]$Destination,
    [ValidateSet('1080p', '4K')][string]$MaxWebcamSize = '1080p'
)

$ErrorActionPreference = 'Stop'
$source = Join-Path $SdkPath 'emulator'
if (-not (Test-Path (Join-Path $source 'emulator.exe'))) { throw "emulator.exe was not found under $source." }
if (Test-Path $Destination) { throw "$Destination already exists. Choose a new folder." }
$emulatorCopy = "$Destination-emulator"
if (Test-Path $emulatorCopy) { throw "$emulatorCopy already exists. Choose a new folder." }

Add-Type -TypeDefinition @'
using System;
using System.Collections.Generic;

public static class EmulatorWebcamPatch {
    // kRequiredDimensions {640,480},{352,288},{320,240},{176,144},{1280,720}, followed by kExtraDimensions {1280,960}.
    static readonly byte[] SizeTable = Ints(640, 480, 352, 288, 320, 240, 176, 144, 1280, 720);
    static readonly byte[] OldSize = Ints(1280, 960);
    static readonly byte[] FullHd = Ints(1920, 1080);
    static readonly byte[] UltraHd = Ints(3840, 2160);

    // mov dword [rsp+48h],0 ; mov dword [rsp+40h],0 ; mov rdx,rsi ; mov r9d,eax ; call ConvertToI420
    static readonly byte[] CallSite = Hex("C744244800000000C7442440000000004889F24189C1E8");

    // Entered by call, so the caller's stack arguments are 8 bytes higher:
    // crop_x [rsp+48h], crop_y [rsp+50h], src_width [rsp+58h], src_height [rsp+60h],
    // crop_width [rsp+68h], crop_height [rsp+70h].
    // crop_x = max(0, src_width - crop_width) / 2 & ~1, likewise crop_y; then jmp ConvertToI420.
    static readonly byte[] Stub = Hex(
        "448B542458" + "442B542468" + "7903" + "4531D2" + "41D1EA" + "4183E2FE" + "4489542448" +
        "448B5C2460" + "442B5C2470" + "7903" + "4531DB" + "41D1EB" + "4183E3FE" + "44895C2450" + "E9");

    public static string Patch(byte[] data, bool ultraHd) {
        int table = FindOne(data, SizeTable, "webcam size table");
        int size = table + SizeTable.Length;
        if (!Matches(data, size, OldSize)) throw new InvalidOperationException("The webcam size after the table is not 1280x960.");

        int peHeader = BitConverter.ToInt32(data, 0x3C);
        int sectionCount = BitConverter.ToUInt16(data, peHeader + 6);
        int optionalSize = BitConverter.ToUInt16(data, peHeader + 20);
        int sections = peHeader + 24 + optionalSize;
        int text = -1;
        for (int i = 0; i < sectionCount; i++) {
            int header = sections + i * 40;
            if (System.Text.Encoding.ASCII.GetString(data, header, 8).TrimEnd('\0') == ".text") { text = header; break; }
        }
        if (text < 0) throw new InvalidOperationException("The .text section was not found.");
        uint virtualSize = BitConverter.ToUInt32(data, text + 8);
        uint virtualAddress = BitConverter.ToUInt32(data, text + 12);
        uint rawSize = BitConverter.ToUInt32(data, text + 16);
        uint rawPointer = BitConverter.ToUInt32(data, text + 20);

        int callOffset = FindOne(data, CallSite, "ConvertToI420 call") + CallSite.Length - 1;
        uint callRva = (uint)callOffset - rawPointer + virtualAddress;
        uint target = (uint)(callRva + 5 + BitConverter.ToInt32(data, callOffset + 1));

        uint stubRva = (virtualAddress + virtualSize + 15) & ~15u;
        int stubLength = Stub.Length + 4;
        int stubOffset = (int)(stubRva - virtualAddress + rawPointer);
        if (stubRva + stubLength > virtualAddress + rawSize) throw new InvalidOperationException("There is no room for the crop stub.");
        for (int i = 0; i < stubLength; i++)
            if (data[stubOffset + i] != 0xCC) throw new InvalidOperationException("The space for the crop stub is in use.");

        // The table has one optional entry. For 4K, 1920x1080 takes the place of 352x288 (the second entry).
        Array.Copy(ultraHd ? UltraHd : FullHd, 0, data, size, FullHd.Length);
        if (ultraHd) Array.Copy(FullHd, 0, data, table + 8, FullHd.Length);
        Array.Copy(Stub, 0, data, stubOffset, Stub.Length);
        Array.Copy(BitConverter.GetBytes((int)(target - (stubRva + (uint)stubLength))), 0, data, stubOffset + Stub.Length, 4);
        Array.Copy(BitConverter.GetBytes((int)(stubRva - (callRva + 5))), 0, data, callOffset + 1, 4);
        Array.Copy(BitConverter.GetBytes(stubRva + (uint)stubLength - virtualAddress), 0, data, text + 8, 4);
        return string.Format("size table 0x{0:X}, crop call 0x{1:X} -> stub 0x{2:X}", size, callRva, stubRva);
    }

    static int FindOne(byte[] data, byte[] pattern, string name) {
        var found = new List<int>();
        for (int i = 0; i <= data.Length - pattern.Length; i++)
            if (data[i] == pattern[0] && Matches(data, i, pattern)) found.Add(i);
        if (found.Count != 1) throw new InvalidOperationException(string.Format("Expected one {0}; found {1}.", name, found.Count));
        return found[0];
    }

    static bool Matches(byte[] data, int offset, byte[] pattern) {
        for (int j = 0; j < pattern.Length; j++) if (data[offset + j] != pattern[j]) return false;
        return true;
    }

    static byte[] Ints(params int[] values) {
        var bytes = new byte[values.Length * 4];
        for (int i = 0; i < values.Length; i++) Array.Copy(BitConverter.GetBytes(values[i]), 0, bytes, i * 4, 4);
        return bytes;
    }

    static byte[] Hex(string hex) {
        var bytes = new byte[hex.Length / 2];
        for (int i = 0; i < bytes.Length; i++) bytes[i] = Convert.ToByte(hex.Substring(i * 2, 2), 16);
        return bytes;
    }
}
'@

# Patch in memory first so an unsupported emulator version fails before anything is copied.
$binaries = Get-ChildItem (Join-Path $source 'qemu\windows-x86_64') -Filter 'qemu-system-x86_64*.exe'
if (-not $binaries) { throw 'No qemu-system-x86_64 binaries were found.' }
$patched = @{}
foreach ($binary in $binaries) {
    $data = [IO.File]::ReadAllBytes($binary.FullName)
    try { $summary = [EmulatorWebcamPatch]::Patch($data, $MaxWebcamSize -eq '4K') }
    catch { throw "$($binary.Name): $($_.Exception.InnerException.Message) This emulator version is not supported." }
    $patched[$binary.Name] = $data
    Write-Host "Prepared $($binary.Name): $summary"
}

Write-Host "Copying $source to $emulatorCopy"
Copy-Item $source $emulatorCopy -Recurse
foreach ($name in $patched.Keys) {
    [IO.File]::WriteAllBytes((Join-Path $emulatorCopy "qemu\windows-x86_64\$name"), $patched[$name])
}

New-Item -ItemType Directory $Destination | Out-Null
Get-ChildItem $SdkPath -Directory | Where-Object Name -ne 'emulator' | ForEach-Object {
    New-Item -ItemType Junction -Path (Join-Path $Destination $_.Name) -Target $_.FullName | Out-Null
}
New-Item -ItemType Junction -Path (Join-Path $Destination 'emulator') -Target $emulatorCopy | Out-Null
Write-Host "Created $Destination. Select it with Browse SDK, then choose a Host webcam source."
