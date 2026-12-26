param(
    [Parameter(Mandatory)][string]$Zip,
    [Parameter(Mandatory)][string]$Output,
    [ValidateRange(60,300)][int]$Seconds=60
)
$ErrorActionPreference="Stop"
$root=New-Item -ItemType Directory -Path (Join-Path $Output ([guid]::NewGuid().ToString("N")))
Expand-Archive -LiteralPath $Zip -DestinationPath $root.FullName
$dir=New-Item -ItemType Directory -Path "$root\Data"
foreach($snow in @($false,$true)){
    $file="$dir\profile.json"
    @{settings=@{modules=@('notes');width=420;height=380;lang='ru';theme='dark';snow=$snow};notes='Widget benchmark'} |
        ConvertTo-Json -Depth 4 | Set-Content $file -Encoding utf8NoBOM
    $time=[Diagnostics.Stopwatch]::StartNew()
    $proc=Start-Process -FilePath "$root\DesktopWidget.exe" -ArgumentList '--portable' -PassThru -WindowStyle Hidden
    try {
        $ready=$proc.WaitForInputIdle(30000)
        $launch=$time.ElapsedMilliseconds
        Start-Sleep -Seconds 7
        $proc.Refresh()
        $cpu=$proc.TotalProcessorTime.TotalSeconds
        $start=$last=$time.Elapsed.TotalSeconds
        $rows=while($last-$start -lt $Seconds) {
            Start-Sleep -Milliseconds 1000
            $proc.Refresh()
            if($proc.HasExited){throw "Early exit"}
            $now=$time.Elapsed.TotalSeconds
            $used=$proc.TotalProcessorTime.TotalSeconds
            [pscustomobject]@{clock=$now-$start;cpu=100*($used-$cpu)/($now-$last)/[Environment]::ProcessorCount;wsMB=$proc.WorkingSet64/1MB;privateMB=$proc.PrivateMemorySize64/1MB}
            $last=$now
            $cpu=$used
        }
        $rows|Export-Csv "$root/snow-$snow.csv" -NoTypeInformation
        $stats=[ordered]@{snowPreference=$snow;inputIdle=$ready;launchMs=$launch;seconds=$last-$start;logical=[Environment]::ProcessorCount}
        foreach($k in 'cpu','wsMB','privateMB'){
            $vals=@($rows.$k | Sort-Object)
            $stats["$k-p50"]=$vals[[math]::Ceiling($vals.Count*0.50)-1]
            $stats["$k-p95"]=$vals[[math]::Ceiling($vals.Count*0.95)-1]
            $stats["$k-avg"]=($vals|Measure-Object -Average).Average
        }
        $stats|ConvertTo-Json|Tee-Object -FilePath "$root/snow-$snow.json"
    } finally { if(!$proc.HasExited){$proc.Kill();$proc.WaitForExit()};$proc.Dispose() }
}
