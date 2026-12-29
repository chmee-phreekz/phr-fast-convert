# Kleines Fenster, aus dem sich eine Datei ziehen lässt, so wie aus dem Explorer.
param([Parameter(Mandatory)][string]$Datei)
Add-Type -AssemblyName System.Windows.Forms, System.Drawing
$form = [System.Windows.Forms.Form]@{ Text = 'Quelle'; StartPosition = 'Manual'; TopMost = $true; BackColor = 'Gold'
    Location = [System.Drawing.Point]::new(40, 760); Size = [System.Drawing.Size]::new(240, 160) }
$form.Add_MouseDown({
    $files = [System.Collections.Specialized.StringCollection]::new()
    [void]$files.Add($Datei)
    $data = [System.Windows.Forms.DataObject]::new()
    $data.SetFileDropList($files)
    [void]$form.DoDragDrop($data, 'Copy')
    $form.Close()
})
[System.Windows.Forms.Application]::Run($form)
