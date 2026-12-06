# publish.bat が終わったときに、その窓が自動で閉じるかどうかを調べる。
# PowerShell・cmd・Git Bash などの開いている窓から実行した場合は、出力がその窓に残るので待たなくてよい。
# エクスプローラーでダブルクリックした場合などは窓が閉じるので、publish.bat が最後にキー入力を待つ。
# 終了コード 0 = 窓は残る（待たない）。それ以外 = 窓が閉じる（待つ）。判定できないときも待つ側に倒す。

$ErrorActionPreference = 'Stop'

try {
    # 同じ窓（コンソール）につながっているプロセスを数える。
    # publish.bat を動かす cmd.exe とこのスクリプトの 2 つだけなら、この窓は publish.bat のために開かれたもの。
    # 3 つ以上なら、もとからあったシェルの窓なので、終わっても閉じない。
    Add-Type -Namespace TurtlePublish -Name ConsoleInfo -MemberDefinition @'
[System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
public static extern uint GetConsoleProcessList(uint[] processList, uint processCount);
'@
    $count = [TurtlePublish.ConsoleInfo]::GetConsoleProcessList((New-Object 'uint32[]' 16), 16)
    if ($count -eq 0) {
        exit 1
    }
    if ($count -ge 3) {
        exit 0
    }

    # 2 つだけでも、開いている cmd の中で実行した場合は、その cmd 自身が publish.bat を動かしている。
    # このとき cmd のコマンドラインに /c はなく、窓は残る。
    $self = Get-CimInstance Win32_Process -Filter "ProcessId=$PID"
    $batch = Get-CimInstance Win32_Process -Filter "ProcessId=$($self.ParentProcessId)"
    if ($null -ne $batch -and $batch.Name -eq 'cmd.exe' -and $batch.CommandLine -notmatch '(?i)\s/c\s') {
        exit 0
    }

    exit 1
} catch {
    exit 1
}
