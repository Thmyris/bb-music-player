<#
.SYNOPSIS
  The version after the given one, 0.01 up, always with two digits after the dot:
  0.21 -> 0.22, 0.29 -> 0.30, 0.99 -> 1.00. An old one-digit "0.2" counts as 0.20.
#>
param([Parameter(Mandatory)][string]$Version)
if ($Version -notmatch '^(\d+)\.(\d{1,2})$') { throw "Version '$Version' is not major.minor." }
$major = [int]$Matches[1]
$minor = if ($Matches[2].Length -eq 1) { [int]$Matches[2] * 10 } else { [int]$Matches[2] }
$minor++
if ($minor -ge 100) { $major++; $minor = 0 }
"{0}.{1:D2}" -f $major, $minor
