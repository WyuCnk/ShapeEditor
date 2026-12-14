param(
    [string]$Repo = 'F:\Code\ShapezEditor\ShapeEditor',
    [string]$BaselineHash = '0xEEF434F6E500E566'
)

# 逐规则实测：在 144,227 条历史失败集上，只删某一条规则的 would_change=0 谓词，
# 看 behavior.hash 是否仍等于基线。结果写 out/prune-safety.tsv。
# 数据来源：out/col-stats-full/column-stats.tsv（全量统计）

$ErrorActionPreference = 'Stop'
chcp 65001 > $null
[Console]::OutputEncoding = [System.Text.UTF8Encoding]::new()

$exe = Join-Path $Repo 'ShapeEditor.Tests\bin\Release\net10.0-windows\ShapeEditor.Tests.exe'
$table = Join-Path $Repo 'tables\conditions-columns-folded.json'
$layerTable = Join-Path $Repo 'tables\conditions-r184.json'
$stats = Join-Path $Repo 'out\col-stats-full\column-stats.tsv'
$history = Join-Path $Repo 'tables\failures-history.bin'
$outDir = Join-Path $Repo 'out\prune-tests'
$tryTable = Join-Path $outDir 'conditions-try.json'
$tryOut = Join-Path $outDir 'run'
$resultPath = Join-Path $outDir 'prune-safety.tsv'

New-Item -ItemType Directory -Force -Path $outDir | Out-Null

$json = Get-Content -Path $table -Raw -Encoding UTF8
$rows = Import-Csv -Path $stats -Delimiter "`t"

# 每条折叠规则的 would_change=0 谓词下标
$wc0 = @{}

foreach ($row in $rows) {
    $idx = [int]$row.pred_index

    if ($idx -ge 0 -and [int]$row.would_change -eq 0) {
        if (-not $wc0.ContainsKey($row.source)) { $wc0[$row.source] = New-Object System.Collections.ArrayList }
        if (-not $wc0[$row.source].Contains($idx)) { [void]$wc0[$row.source].Add($idx) }
    }
}

function Get-Rules([string]$jsonText) {
    $doc = $jsonText | ConvertFrom-Json
    $list = @()
    foreach ($tn in $doc.tables.PSObject.Properties.Name) {
        foreach ($r in $doc.tables.$tn.rules) { $list += [pscustomobject]@{ Table = $tn; Rule = $r } }
    }
    return [pscustomobject]@{ Doc = $doc; Rules = $list }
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

function Test-Hash([hashtable]$removeMap) {
    Build-Table -removeMap $removeMap -outPath $tryTable

    & $exe --g5 run --file $history --table column --layer-table $layerTable `
        --conditions $tryTable --mode full --fill fast --mirror-check --behavior-hash `
        --threads 8 --out $tryOut 2>&1 | Out-Null

    $hashLine = Get-Content -Path (Join-Path $tryOut 'behavior.hash') -Encoding UTF8 | Where-Object { $_ -match '^hash' }
    return ($hashLine -split '\s+')[1]
}

# 候选：靠 parse 得到候选规则清单（baseOwner 的判断交给调用方传 / 这里直接全量试）
$candidates = @($wc0.Keys | Sort-Object)

$lines = New-Object System.Collections.ArrayList
[void]$lines.Add("source`tremoved`tsafe`thash")

$safeCount = 0
$unsafeCount = 0
$n = 0

foreach ($src in $candidates) {
    $n++
    $indices = @($wc0[$src] | Sort-Object -Unique)
    $hash = Test-Hash @{ $src = $indices }
    $safe = ($hash -eq $BaselineHash)

    if ($safe) { $safeCount++ } else { $unsafeCount++ }

    [void]$lines.Add(("{0}`t[{1}]`t{2}`t{3}" -f $src, ($indices -join ','), $safe, $hash))
    Write-Host ("[{0}/{1}] {2} remove=[{3}] safe={4} hash={5}" -f $n, $candidates.Count, $src, ($indices -join ','), $safe, $hash)
}

$lines | Set-Content -Path $resultPath -Encoding UTF8

Write-Host ""
Write-Host ("安全 {0}；不安全 {1}；结果 {2}" -f $safeCount, $unsafeCount, $resultPath)
