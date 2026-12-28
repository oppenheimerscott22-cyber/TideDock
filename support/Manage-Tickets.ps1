# PowerShell 7. Requires an authenticated Tencent CloudBase CLI.
[CmdletBinding()]
param(
 [string]$Cli='tcb',
 [string]$Environment='tide-tickets-d0g4mheg4e1cc7c5b',
 [ValidatePattern('^[a-f0-9]{24}$')][string]$Id,
 [ValidateSet('待受理','处理中','待补充','已解决','已关闭')][string]$Status,
 [ValidateLength(1,800)][string]$Reply
)
$ErrorActionPreference='Stop'
$q='select _id, title, area, version, status, to_timestamp(created/1000) as submitted from public.tide_private_tickets order by created desc limit 50'
if ($Id) { $q="select _id,title,area,version,details,steps,status,answer from public.tide_private_tickets where _id='$Id'" }
if ($Status -or $Reply) {
 if (!$Id -or !$Status -or [string]::IsNullOrWhiteSpace($Reply)) {throw 'Supply Id, Status and Reply together.'}
 $hex=[Convert]::ToHexString([Text.Encoding]::UTF8.GetBytes($Reply))
 $q="update public.tide_private_tickets set status='$Status',answer=convert_from(decode('$hex','hex'),'UTF8') where _id='$Id' returning _id,status"
}
$r=(& $Cli pg query -e $Environment --sql $q --json | Out-String) | ConvertFrom-Json
if ($LASTEXITCODE -or $r.error){ throw 'CloudBase query failed; check CLI login and permissions.' }
$r.data.Rows
