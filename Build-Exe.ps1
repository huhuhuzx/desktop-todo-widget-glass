param()

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$csc = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe'

$refs = @(
    'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\WPF\WindowsBase.dll',
    'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\WPF\PresentationCore.dll',
    'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\WPF\PresentationFramework.dll',
    'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\System.Xaml.dll'
)

$resources = @(
    'UI.xaml',
    'DesktopTodo.cs',
    'Motion.cs',
    'Planning.cs',
    'Workspace.cs'
)

$sources = @(
    'DesktopTodo.cs',
    'Motion.cs',
    'Planning.cs',
    'Workspace.cs',
    'PlanningChecks.cs'
)

$args = @(
    '/nologo',
    '/target:winexe',
    '/platform:anycpu',
    '/optimize+',
    ('/out:' + [IO.Path]::Combine($root, '流光日程.exe')),
    ('/win32icon:' + [IO.Path]::Combine($root, '桌面日程.ico')),
    ('/win32manifest:' + [IO.Path]::Combine($root, 'app.manifest'))
)

foreach ($res in $resources) {
    $args += ('/resource:' + [IO.Path]::Combine($root, $res) + ',' + $res)
}

foreach ($ref in $refs) {
    $args += ('/reference:' + $ref)
}

foreach ($src in $sources) {
    $args += [IO.Path]::Combine($root, $src)
}

& $csc $args
if ($LASTEXITCODE -ne 0) {
    throw '编译失败'
}

Write-Output '流光日程.exe 编译成功。'
