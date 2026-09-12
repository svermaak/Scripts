<#
.SYNOPSIS
    Projects account balances forward against scheduled commitments and reports
    where a debit order or scheduled payment will bounce.

.DESCRIPTION
    Built for the case where income lands in one country and obligations debit in
    another. Scheduled payments fail not because the money does not exist, but
    because it is not in the right account on the right day. This script models
    each account separately, in its own currency, and reports the first day the
    projected balance goes past the overdraft limit.

    No network calls, no credentials, no account identifiers. It reads two CSV
    files that you maintain yourself and keep out of source control.

.PARAMETER BalancesPath
    CSV of current balances. Columns: Account, Currency, Balance, OverdraftLimit.
    OverdraftLimit is a positive number describing how far below zero the account
    may legally go. Use 0 for accounts with no facility.

.PARAMETER CommitmentsPath
    CSV of recurring commitments. Columns: Account, Description, Currency, Amount,
    DayOfMonth, Category, Essential. Amount is positive for money out and negative
    for money in, so salary and transfers between countries are modelled the same
    way as a levy. DayOfMonth is 1-31 and is clamped to the last day of short months.

.PARAMETER HorizonDays
    How far forward to project. Defaults to 90.

.PARAMETER StartDate
    Projection start. Defaults to today.

.PARAMETER PassThru
    Emit the dated ledger as objects in addition to printing the report, so the
    projection can be piped into Export-Csv or filtered further.

.EXAMPLE
    .\Get-CashflowSnapshot.ps1 -BalancesPath .\balances.csv -CommitmentsPath .\commitments.csv

.EXAMPLE
    .\Get-CashflowSnapshot.ps1 -HorizonDays 180 | Format-Table -AutoSize

.NOTES
    Author: Shaun Vermaak
    Currencies are never converted. An account is only ever compared against
    commitments in its own currency, because a balance in one country cannot
    settle a debit order in another without a transfer you have actually scheduled.
    Model that transfer as a commitment row in both accounts.
#>

[CmdletBinding()]
param (
    [string] $BalancesPath = "$PSScriptRoot\balances.csv",
    [string] $CommitmentsPath = "$PSScriptRoot\commitments.csv",
    [int] $HorizonDays = 90,
    [datetime] $StartDate = (Get-Date).Date,

    [switch] $PassThru
)

$ErrorActionPreference = "Stop"

function Get-ScheduledDate
{
    # Clamps a day-of-month to months that are too short to contain it, so a
    # commitment on the 31st still falls due in February.
    param (
        [int] $Year,
        [int] $Month,
        [int] $DayOfMonth
    )

    $daysInMonth = [datetime]::DaysInMonth($Year, $Month)
    $day = [Math]::Min($DayOfMonth, $daysInMonth)

    return (Get-Date -Year $Year -Month $Month -Day $day).Date
}

function Write-Report
{
    # Format-Table alone renders nothing when the host has no console width, which
    # is the case under CI, redirection and remote sessions. Forcing a width makes
    # the report survive being piped to a file.
    param (
        [Parameter(ValueFromPipeline = $true)] [object] $InputObject,
        [int] $Width = 200
    )

    begin
    {
        $collected = New-Object System.Collections.Generic.List[object]
    }

    process
    {
        # A process block is required: bound without one, $InputObject would hold
        # only the last item off the pipeline and every report would show one row.
        if ($null -ne $InputObject)
        {
            $collected.Add($InputObject)
        }
    }

    end
    {
        if ($collected.Count -eq 0)
        {
            return
        }

        $text = $collected | Format-Table -AutoSize | Out-String -Width $Width
        Write-Host $text.TrimEnd()
        Write-Host ""
    }
}

function Get-Sum
{
    # Measure-Object returns $null for an empty set, which then poisons any
    # arithmetic downstream. Always hand back a decimal.
    param (
        [object[]] $Rows
    )

    if (-not $Rows)
    {
        return [decimal] 0
    }

    $total = ($Rows | Measure-Object -Property Amount -Sum).Sum

    if ($null -eq $total)
    {
        return [decimal] 0
    }

    return [decimal] $total
}

function Import-FinanceCsv
{
    param (
        [string] $Path,
        [string[]] $RequiredColumns
    )

    if (-not (Test-Path -LiteralPath $Path))
    {
        throw "File not found: $Path. Copy the matching .template.csv and fill it in."
    }

    $rows = @(Import-Csv -LiteralPath $Path)

    if ($rows.Count -eq 0)
    {
        throw "No rows found in $Path."
    }

    $columns = $rows[0].PSObject.Properties.Name
    $missing = $RequiredColumns | Where-Object { $_ -notin $columns }

    if ($missing)
    {
        throw "$Path is missing required column(s): $($missing -join ', ')"
    }

    return $rows
}

$balances = Import-FinanceCsv -Path $BalancesPath -RequiredColumns @("Account", "Currency", "Balance", "OverdraftLimit")
$commitments = Import-FinanceCsv -Path $CommitmentsPath -RequiredColumns @("Account", "Description", "Currency", "Amount", "DayOfMonth", "Category", "Essential")

$endDate = $StartDate.AddDays($HorizonDays)

# Expand every recurring commitment into dated occurrences inside the horizon.
$occurrences = foreach ($commitment in $commitments)
{
    $cursor = Get-Date -Year $StartDate.Year -Month $StartDate.Month -Day 1

    while ($cursor -le $endDate)
    {
        $due = Get-ScheduledDate -Year $cursor.Year -Month $cursor.Month -DayOfMonth ([int] $commitment.DayOfMonth)

        if ($due -ge $StartDate -and $due -le $endDate)
        {
            [pscustomobject] @{
                Account     = $commitment.Account
                Currency    = $commitment.Currency
                Description = $commitment.Description
                Category    = $commitment.Category
                Essential   = [bool]::Parse($commitment.Essential)
                Amount      = [decimal] $commitment.Amount
                DueDate     = $due
            }
        }

        $cursor = $cursor.AddMonths(1)
    }
}

$breaches = New-Object System.Collections.Generic.List[object]
$warned = New-Object System.Collections.Generic.HashSet[string]
$ledger = New-Object System.Collections.Generic.List[object]

foreach ($account in $balances)
{
    $running = [decimal] $account.Balance
    $floor = -1 * [Math]::Abs([decimal] $account.OverdraftLimit)

    $accountOccurrences = @($occurrences | Where-Object { $_.Account -eq $account.Account } | Sort-Object DueDate, Description)

    foreach ($occurrence in $accountOccurrences)
    {
        if ($occurrence.Currency -ne $account.Currency)
        {
            if ($warned.Add("$($account.Account)|$($occurrence.Description)"))
            {
                Write-Warning "Skipping '$($occurrence.Description)': $($occurrence.Currency) commitment on a $($account.Currency) account. Model the conversion as an explicit transfer."
            }

            continue
        }

        $running -= $occurrence.Amount

        $entry = [pscustomobject] @{
            Account          = $account.Account
            Currency         = $account.Currency
            DueDate          = $occurrence.DueDate
            Description      = $occurrence.Description
            Category         = $occurrence.Category
            Essential        = $occurrence.Essential
            Amount           = $occurrence.Amount
            ProjectedBalance = $running
            Floor            = $floor
            Breach           = ($running -lt $floor)
        }

        $ledger.Add($entry)

        if ($entry.Breach)
        {
            $breaches.Add($entry)
        }
    }
}

# Report: first breach per account is the one that actually matters, because
# everything after it is a consequence rather than an independent problem.
$firstBreaches = $breaches |
    Group-Object Account |
    ForEach-Object {
        $first = $_.Group | Sort-Object DueDate | Select-Object -First 1

        [pscustomobject] @{
            Account   = $first.Account
            Currency  = $first.Currency
            FirstFail = $first.DueDate.ToString("yyyy-MM-dd")
            Payment   = $first.Description
            Amount    = $first.Amount
            ShortBy   = [Math]::Round([Math]::Abs($first.ProjectedBalance - $first.Floor), 2)
            Essential = $first.Essential
        }
    }

Write-Host ""
Write-Host "Cashflow projection $($StartDate.ToString('yyyy-MM-dd')) to $($endDate.ToString('yyyy-MM-dd'))" -ForegroundColor Cyan
Write-Host ""

if ($firstBreaches)
{
    Write-Host "Scheduled payments that will fail:" -ForegroundColor Red
    $firstBreaches | Sort-Object FirstFail | Write-Report
}
else
{
    Write-Host "No projected failures over the horizon." -ForegroundColor Green
    Write-Host ""
}

# Monthly commitment load per account, split by whether you could stop it.
$load = $commitments |
    Group-Object Account, Currency |
    ForEach-Object {
        $group = $_.Group
        $out = $group | Where-Object { [decimal] $_.Amount -gt 0 }
        $inflow = $group | Where-Object { [decimal] $_.Amount -lt 0 }

        $essential = Get-Sum -Rows @($out | Where-Object { [bool]::Parse($_.Essential) })
        $discretionary = Get-Sum -Rows @($out | Where-Object { -not [bool]::Parse($_.Essential) })
        $income = Get-Sum -Rows @($inflow)

        [pscustomobject] @{
            Account       = $group[0].Account
            Currency      = $group[0].Currency
            Inflow        = [Math]::Round($income * -1, 2)
            Essential     = [Math]::Round($essential, 2)
            Discretionary = [Math]::Round($discretionary, 2)
            Headroom      = [Math]::Round(($income * -1) - $essential - $discretionary, 2)
        }
    }

Write-Host "Monthly commitment load:" -ForegroundColor Cyan
$load | Sort-Object Account | Write-Report

# Discretionary spend is the lever you control without renegotiating anything.
$cuttable = $commitments |
    Where-Object { -not [bool]::Parse($_.Essential) -and [decimal] $_.Amount -gt 0 } |
    Sort-Object { [decimal] $_.Amount } -Descending |
    Select-Object Description, Currency, @{ Name = "Monthly"; Expression = { [decimal] $_.Amount } }, @{ Name = "Annual"; Expression = { [Math]::Round([decimal] $_.Amount * 12, 2) } }

if ($cuttable)
{
    Write-Host "Discretionary commitments, largest first:" -ForegroundColor Cyan
    $cuttable | Write-Report
}

if ($PassThru)
{
    return $ledger
}
