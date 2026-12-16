# Dev-only: dump embedded win32 manifest of an exe.
param([string]$Exe = '')
$ErrorActionPreference = 'Stop'
Add-Type @"
using System;
using System.Runtime.InteropServices;
public class Mani {
  [DllImport("kernel32.dll", SetLastError=true, CharSet=CharSet.Unicode)]
  public static extern IntPtr LoadLibraryEx(string f, IntPtr h, uint flags);
  [DllImport("kernel32.dll", SetLastError=true)]
  public static extern IntPtr FindResource(IntPtr h, IntPtr name, IntPtr type);
  [DllImport("kernel32.dll", SetLastError=true)]
  public static extern IntPtr LoadResource(IntPtr h, IntPtr res);
  [DllImport("kernel32.dll")]
  public static extern IntPtr LockResource(IntPtr data);
  [DllImport("kernel32.dll")]
  public static extern uint SizeofResource(IntPtr h, IntPtr res);
  [DllImport("kernel32.dll")]
  public static extern bool FreeLibrary(IntPtr h);
}
"@
$h = [Mani]::LoadLibraryEx($Exe, [IntPtr]::Zero, 2)
if ($h -eq [IntPtr]::Zero) { throw 'load fail' }
$r = [Mani]::FindResource($h, [IntPtr]1, [IntPtr]24)
if ($r -eq [IntPtr]::Zero) {
    Write-Output 'NO MANIFEST RESOURCE'
    [Mani]::FreeLibrary($h) | Out-Null
    exit 0
}
$d = [Mani]::LoadResource($h, $r)
$ptr = [Mani]::LockResource($d)
$n = [Mani]::SizeofResource($h, $r)
$bytes = New-Object byte[] $n
[Runtime.InteropServices.Marshal]::Copy($ptr, $bytes, 0, $n)
[Text.Encoding]::UTF8.GetString($bytes)
[Mani]::FreeLibrary($h) | Out-Null