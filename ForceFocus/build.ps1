# Builds ForceFocus.exe with the C# compiler included in Windows (.NET Framework 4.x). No downloads needed.
$fw  = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319"
$wpf = "$fw\WPF"
& "$fw\csc.exe" /nologo /target:winexe /platform:x64 /optimize+ /out:"$PSScriptRoot\ForceFocus.exe" `
    /r:System.Management.dll /r:System.Web.Extensions.dll /r:"$wpf\UIAutomationClient.dll" /r:"$wpf\UIAutomationTypes.dll" /r:"$wpf\WindowsBase.dll" `
    "$PSScriptRoot\ForceFocus.cs"
