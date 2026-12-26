# Собирает Water.hlsl в Water.ps. Компилятор шейдеров есть в самой Windows.
$ErrorActionPreference = 'Stop'
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class Shader {
    [ComImport, Guid("8BA5FB08-5195-40e2-AC58-0D989C3A0102"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IBlob { [PreserveSig] IntPtr Data(); [PreserveSig] IntPtr Size(); }
    [DllImport("d3dcompiler_47.dll")]
    static extern int D3DCompile(byte[] source, IntPtr size, [MarshalAs(UnmanagedType.LPStr)] string name, IntPtr defines, IntPtr include,
        [MarshalAs(UnmanagedType.LPStr)] string entry, [MarshalAs(UnmanagedType.LPStr)] string target, uint flags, uint effect, out IBlob code, out IBlob errors);
    static byte[] Read(IBlob blob) { var bytes = new byte[(int)blob.Size()]; Marshal.Copy(blob.Data(), bytes, 0, bytes.Length); return bytes; }
    public static byte[] Compile(byte[] source) {
        IBlob code, errors;
        int result = D3DCompile(source, (IntPtr)source.Length, "Water.hlsl", IntPtr.Zero, IntPtr.Zero, "main", "ps_3_0", 1 << 15, 0, out code, out errors);
        if (result < 0) throw new Exception(errors == null ? "0x" + result.ToString("X") : System.Text.Encoding.ASCII.GetString(Read(errors)));
        return Read(code);
    }
}
'@
$code = [Shader]::Compile([IO.File]::ReadAllBytes("$PSScriptRoot\Water.hlsl"))
[IO.File]::WriteAllBytes("$PSScriptRoot\Water.ps", $code)
"Water.ps: $($code.Length) байт"
