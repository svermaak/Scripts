# Personal Finance

A cashflow projector for the case where income lands in one country and
obligations debit in another.

Scheduled payments usually fail for a boring reason: the money exists, but not in
the right account on the right day. A single blended budget hides that, because it
nets a healthy balance in one currency against a starving account in another.
`Get-CashflowSnapshot.ps1` refuses to net them. It models each account separately,
in its own currency, and tells you the first date a debit order will bounce.

## Usage

```powershell
Copy-Item balances.template.csv balances.csv
Copy-Item commitments.template.csv commitments.csv
# fill both in, then
.\Get-CashflowSnapshot.ps1
```

Useful variations:

```powershell
.\Get-CashflowSnapshot.ps1 -HorizonDays 180
.\Get-CashflowSnapshot.ps1 -PassThru | Export-Csv projection.csv -NoTypeInformation
```

## The two input files

`balances.csv` is where each account stands today.

| Column | Meaning |
| --- | --- |
| `Account` | Your own label. Must match the `Account` column in commitments. |
| `Currency` | Three-letter code. Never converted, only compared. |
| `Balance` | Current balance. Negative if the account is overdrawn. |
| `OverdraftLimit` | How far below zero the account may legally go, as a positive number. Use `0` where there is no facility. |

`commitments.csv` is everything that recurs.

| Column | Meaning |
| --- | --- |
| `Account` | Which account it hits. |
| `Description` | What it is. |
| `Currency` | Must match the account's currency, or the row is skipped with a warning. |
| `Amount` | Positive for money out, negative for money in. |
| `DayOfMonth` | 1-31, clamped to the last day of shorter months. |
| `Category` | Your own grouping. |
| `Essential` | `true` or `false`. Drives the discretionary report. |

## Modelling a cross-border transfer

A balance in one country cannot settle a debit order in another. Model the
transfer explicitly, as two rows, so its timing is visible:

```csv
AU-Everyday,Transfer to ZA,AUD,1050.00,12,Transfer,true
ZA-Current,Transfer from AU,ZAR,-11500.00,12,Transfer,true
```

Now moving that day earlier in the month is a one-character edit, and the
projection tells you immediately whether it stops the bounce. That is the whole
point of the tool: the fix for a failing debit order is usually a date, not more
money.

## What it reports

- **Scheduled payments that will fail.** The first breach per account, and how far
  past the limit it goes. Everything after the first breach is a consequence, so
  only the first one is worth acting on.
- **Monthly commitment load.** Inflow, essential spend, discretionary spend and
  the headroom left over, per account and currency. A negative headroom means the
  account cannot fund itself and depends on a transfer.
- **Discretionary commitments, largest first,** with the annual cost, because a
  monthly figure understates what a subscription actually takes.

## Privacy

`balances.csv` and `commitments.csv` are gitignored. Keep them that way. The
templates carry illustrative numbers only, and the script makes no network calls
and reads no credentials.
