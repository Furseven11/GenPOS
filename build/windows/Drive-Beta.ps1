<#
.SYNOPSIS
  Presses the buttons of the Beta app for Watch-Start.ps1: fills it with the sample store, signs in and stays on Home.
  Writes when it did what to -Marks (UTC, one line each). Test machine only.
#>
[CmdletBinding()]
param([Parameter(Mandatory)] [int] $ProcessId, [Parameter(Mandatory)] [string] $Marks)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
$auto = [System.Windows.Automation.AutomationElement]

function Say([string] $text) { Add-Content -Path $Marks -Value ('{0:O}|{1}' -f [DateTime]::UtcNow, $text) }

function Find([string] $name, [int] $seconds = 30) {
    $mine = New-Object System.Windows.Automation.PropertyCondition ($auto::ProcessIdProperty), $ProcessId
    $named = New-Object System.Windows.Automation.PropertyCondition ($auto::NameProperty), $name
    $button = New-Object System.Windows.Automation.PropertyCondition ($auto::ControlTypeProperty), ([System.Windows.Automation.ControlType]::Button)
    $both = New-Object System.Windows.Automation.AndCondition $named, $button
    $until = (Get-Date).AddSeconds($seconds)
    while ((Get-Date) -lt $until) {
        foreach ($window in $auto::RootElement.FindAll('Children', $mine)) {
            $found = $window.FindFirst('Descendants', $both)
            if ($found -and $found.Current.IsEnabled) { return $found }
        }
        Start-Sleep -Milliseconds 200
    }
    throw "Button not found: $name"
}

function Press([string] $name, [int] $seconds = 30) {
    $button = Find $name $seconds
    $button.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
}

try {
    Press 'Fill with a sample store'; Say 'fills the sample store'
    Press 'OK' 900; Say 'sample store ready, to Sign in'
    Start-Sleep -Seconds 4
    Press 'Beta Owner'; Say 'chose the name'
    Start-Sleep -Seconds 1
    foreach ($digit in '2', '4', '6', '8', '1', '0') { Press $digit }
    Say 'typed the PIN'
    Start-Sleep -Seconds 20
    Say 'end'
}
catch { Say "end, could not go on: $_" }
