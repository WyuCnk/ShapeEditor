param(
    [string]$Repo = 'F:\Code\ShapezEditor\ShapeEditor',
    [string]$BaselineHash = '0xEEF434F6E500E566'
)

# 增量验证：按 prune-safety.tsv 里 safe=True 的规则，一条一条加进待删集合，
# 每次都在 144,227 条历史失败集上复验 behavior.hash；不等就跳过这一条。
# 产物：out/prune-tests/accepted.json（source -> 下标数组）、conditions-greedy.json

$ErrorActionPreference = 'Stop'
chcp 65001 > $null
[Console]::OutputEncoding = [System.Text.UTF8Encoding]::new()

$exe = Join-Path $Repo 'ShapeEditor.Tests\bin\Release\net10.0-windows\ShapeEditor.Tests.exe'
$table = Join-Path $Repo 'tables\conditions-columns-folded.json'
$layerTable = Join-Path $Repo 'tables\conditions-r184.json'
$history = Join-Path $Repo 'tables\failures-history.bin'
$outDir = Join-Path $Repo 'out\prune-tests'
$tryTable = Join-Path $outDir 'conditions-try.json'
$tryOut = Join-Path $outDir 'run'
$resultPath = Join-Path $outDir 'prune-greedy.tsv'

New-Item -ItemType Directory -Force -Path $outDir | Out-Null

$json = Get-Content -Path $table -Raw -Encoding UTF8

$safe = [ordered]@{}
foreach ($line in (Get-Content (Join-Path $outDir 'prune-safety.tsv') -Encoding UTF8 | Select-Object -Skip 1)) {
    $parts = $line -split "`t"
    if ($parts[2] -eq 'True') {
        $safe[$parts[0]] = @($parts[1].Trim('[', ']') -split ',' | ForEach-Object { [int]$_ })
    }
}

function Build-Table([hashtable]$removeMap, [string]$outPath) {
    $doc = $json | ConvertFrom-Json

    foreach ($tn in $doc.tables.PSObject.Properties.Name) {
        $node = $doc.tables.$tn

        foreach ($rule in $node.rules) {
            $src = [string]$rule.source

            if ($removeMap.ContainsKey($src)) {
                $indices = @($removeMap[$src] | Sort-Object -Unique)
                $cond = @($rule.conditions)
                $kept = @()
                for ($i = 0; $i -lt $cond.Count; $i++) {
                    if ($indices -notcontains $i) { $kept += $cond[$i] }
                }
                $rule.conditions = @($kept)
            }
        }
    }

    $doc | ConvertTo-Json -Depth 32 | Set-Content -Path $outPath -Encoding UTF8
}

function Get-Hash([hashtable]$removeMap) {
    Build-Table -removeMap $removeMap -outPath $tryTable

    & $exe --g5 run --file $history --table column --layer-table $layerTable `
        --conditions $tryTable --mode full --fill fast --mirror-check --behavior-hash `
        --threads 8 --out $tryOut 2>&1 | Out-Null

    $line = Get-Content -Path (Join-Path $tryOut 'behavior.hash') -Encoding UTF8 | Where-Object { $_ -match '^hash' }
    return ($line -split '\s+')[1]
}

$accepted = @{}
$lines = New-Object System.Collections.ArrayList
[void]$lines.Add("source`tindices`taccepted`thash")
$kept = 0
$skipped = 0
$n = 0
$total = $safe.Count

foreach ($src in $safe.Keys) {
    $n++
    $trial = @{}

    foreach ($k in $accepted.Keys) { $trial[$k] = $accepted[$k] }

    $trial[$src] = $safe[$src]
    $hash = Get-Hash $trial
    $ok = ($hash -eq $BaselineHash)

    if ($ok) { $accepted[$src] = $safe[$src]; $kept++ } else { $skipped++ }

    [void]$lines.Add(("{0}`t[{1}]`t{2}`t{3}" -f $src, ($safe[$src] -join ','), $ok, $hash))
    Write-Host ("[{0}/{1}] {2} accepted={3} hash={4}" -f $n, $total, $src, $ok, $hash)

    $lines | Set-Content -Path $resultPath -Encoding UTF8

}

$accepted | ConvertTo-Json -Depth 6 | Set-Content -Path (Join-Path $outDir 'accepted.json') -Encoding UTF8

# 生成最终表
$finalMap = @{}
foreach ($k in $accepted.Keys) { $finalMap[$k] = $accepted[$k] }
Build-Table -removeMap $finalMap -outPath (Join-Path $Repo 'out\conditions-columns-pruned.json')

$finalHash = Get-Hash $finalMap
Write-Host ""
Write-Host ("接受 {0} 条；跳过 {1} 条；最终 hash {2}（基线 {3}）" -f $kept, $skipped, $finalHash, $BaselineHash)
