param(
    [Parameter(Mandatory = $true)][string]$Stats,
    [Parameter(Mandatory = $true)][string]$Table,
    [Parameter(Mandatory = $true)][string]$Out
)

# 阶段 B-3：按 column-stats.tsv 裁剪列条件表
#   ① 顶层谓词 would_change == 0 ⇒ 冗余，从 conditions 里删掉
#   ② 整条规则 hit == 0 且 covered == 0 才可删；同源分支（同 ruleId）必须同生共死，
#      只要该源规则还有存活分支，就不删任何分支。
# 保留原 order 编号；其余字段原样保留。

$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [System.Text.UTF8Encoding]::new()

$rows = Import-Csv -Path $Stats -Delimiter "`t"
Write-Host ("column-stats 行数：" + $rows.Count)

# source（如 L4#10/q1）是每条折叠规则的唯一键
$ruleHit = @{}
$ruleCovered = @{}
$redundant = @{}

foreach ($row in $rows) {
    $src = [string]$row.source

    if (-not $ruleHit.ContainsKey($src)) {
        $ruleHit[$src] = [int]$row.hit
        $ruleCovered[$src] = [int]$row.covered
    }

    $predIndex = [int]$row.pred_index

    if ($predIndex -ge 0 -and [int]$row.would_change -eq 0) {
        $redundant["$src|$predIndex"] = $true
    }
}

$json = Get-Content -Path $Table -Raw -Encoding UTF8
$doc = $json | ConvertFrom-Json

# 先按 ruleId 分组，判断哪些源规则的所有分支都死了
$branchesByRuleId = @{}
foreach ($tableName in $doc.tables.PSObject.Properties.Name) {
    foreach ($rule in $doc.tables.$tableName.rules) {
        $rid = [string]$rule.ruleId
        if (-not $branchesByRuleId.ContainsKey($rid)) {
            $branchesByRuleId[$rid] = New-Object System.Collections.ArrayList
        }
        [void]$branchesByRuleId[$rid].Add($rule)
    }
}

# would_change 只在每个 (层, order, 源规则) 组的 base row（最小列）上插桩；
# 组里其他分支行的谓词统计恒为 0，不能据此删。这里算出 base row 属于哪条折叠规则。
$rowsByGroup = @{}

foreach ($tableName2 in $doc.tables.PSObject.Properties.Name) {
    foreach ($rule2 in $doc.tables.$tableName2.rules) {
        $cols2 = @()

        if ($rule2.columns) { $cols2 = @($rule2.columns) }
        elseif ($rule2.column) { $cols2 = @($rule2.column) }

        $gkey2 = "$($rule2.layer)|$($rule2.order)|$($rule2.ruleId)"

        if (-not $rowsByGroup.ContainsKey($gkey2)) {
            $rowsByGroup[$gkey2] = New-Object System.Collections.ArrayList
        }

        foreach ($c2 in $cols2) {
            [void]$rowsByGroup[$gkey2].Add(@{ Col = [string]$c2; Source = [string]$rule2.source })
        }
    }
}

$baseOwner = @{}

foreach ($gkey2 in $rowsByGroup.Keys) {
    $members2 = $rowsByGroup[$gkey2]
    $minCol2 = ($members2 | ForEach-Object { $_.Col } | Sort-Object | Select-Object -First 1)

    foreach ($member2 in ($members2 | Where-Object { $_.Col -eq $minCol2 })) {
        $baseOwner[$member2.Source] = $true
    }
}

$deadRuleIds = @{}

foreach ($rid in $branchesByRuleId.Keys) {
    $allDead = $true

    foreach ($rule in $branchesByRuleId[$rid]) {
        $src = [string]$rule.source

        if (-not $ruleHit.ContainsKey($src)) { $allDead = $false; break }

        if (-not ($ruleHit[$src] -eq 0 -and $ruleCovered[$src] -eq 0)) {
            $allDead = $false
            break
        }
    }

    if ($allDead) { $deadRuleIds[$rid] = $true }
}

Write-Host ("冗余谓词：" + $redundant.Count + "；全死源规则（ruleId）：" + $deadRuleIds.Count)

$removedRules = 0
$removedPredicates = 0
$keptRules = 0

foreach ($tableName in $doc.tables.PSObject.Properties.Name) {
    $tableNode = $doc.tables.$tableName
    $kept = New-Object System.Collections.ArrayList

    foreach ($rule in $tableNode.rules) {
        if ($deadRuleIds.ContainsKey([string]$rule.ruleId)) {
            $removedRules++
            continue
        }

        $src = [string]$rule.source
        $conditions = @($rule.conditions)
        $newConditions = New-Object System.Collections.ArrayList
        $index = 0

        # 只有 continue=false 的规则才记 would_change；continue=true 的恒为 0，不能据此删。
        $canPrune = ([string]$rule.continue -eq 'False') -and $baseOwner.ContainsKey($src)

        foreach ($condition in $conditions) {
            if ($canPrune -and $redundant.ContainsKey("$src|$index")) {
                $removedPredicates++
            }
            else {
                [void]$newConditions.Add($condition)
            }

            $index++
        }

        $rule.conditions = @($newConditions.ToArray())
        [void]$kept.Add($rule)
        $keptRules++
    }

    $tableNode.rules = @($kept.ToArray())
}

$outDir = Split-Path -Parent $Out

if ($outDir -and -not (Test-Path $outDir)) {
    New-Item -ItemType Directory -Force -Path $outDir | Out-Null
}

$doc | ConvertTo-Json -Depth 32 | Set-Content -Path $Out -Encoding UTF8

Write-Host ""
Write-Host ("保留规则 " + $keptRules + " 条；删除规则 " + $removedRules + " 条；删除冗余谓词 " + $removedPredicates + " 个")
Write-Host ("输出：" + $Out)
