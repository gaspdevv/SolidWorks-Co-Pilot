param(
    [Parameter(Mandatory)][string]$Addin,
    [Parameter(Mandatory)][string]$DrawingLibrary,
    [Parameter(Mandatory)][string]$CecilAssembly
)
$ErrorActionPreference = 'Stop'
$null = [Reflection.Assembly]::LoadFrom((Resolve-Path -LiteralPath $CecilAssembly).Path)
$module = [Mono.Cecil.ModuleDefinition]::ReadModule($Addin, [Mono.Cecil.ReaderParameters]@{InMemory=$true})
$library = [Mono.Cecil.ModuleDefinition]::ReadModule($DrawingLibrary)
try {
    if ($module.Assembly.Name.HasPublicKey) { throw 'Beklenmeyen imzali eklenti.' }
    $controller = $module.GetType('SolidWorksCopilot.SolidWorksController')
    $app = $controller.Fields | Where-Object Name -eq '_app'
    $activeModel = $controller.Methods | Where-Object Name -eq 'GetActiveModel'
    $implementation = $library.GetType('Pronom.Copilot.Odoo.OtomatikTeknikResim').Methods |
        Where-Object Name -eq 'CreateManufacturingDrawing'
    $generator = $module.ImportReference($implementation)
    foreach ($name in @('CreateDrawing', 'CreateSmartDrawing')) {
        $method = $controller.Methods | Where-Object Name -eq $name
        if (!$method.HasBody -or $method.Parameters.Count -ne 1) { throw "Beklenmeyen CAD komutu: $name" }
        $method.Body = [Mono.Cecil.Cil.MethodBody]::new($method)
        $il = $method.Body.GetILProcessor()
        $il.Emit([Mono.Cecil.Cil.OpCodes]::Ldarg_0)
        $il.Emit([Mono.Cecil.Cil.OpCodes]::Ldfld, $app)
        $il.Emit([Mono.Cecil.Cil.OpCodes]::Ldarg_0)
        $il.Emit([Mono.Cecil.Cil.OpCodes]::Call, $activeModel)
        $il.Emit([Mono.Cecil.Cil.OpCodes]::Call, $generator)
        if ($method.ReturnType.FullName -eq 'System.Void') { $il.Emit([Mono.Cecil.Cil.OpCodes]::Pop) }
        $il.Emit([Mono.Cecil.Cil.OpCodes]::Ret)
    }

    # The A4 profile has one fixed title block. Remove the old per-command format chooser.
    $form = $module.GetType('SolidWorksCopilot.MainForm')
    $plan = $form.Methods | Where-Object Name -eq 'AddPlanBubble'
    $code = $plan.Body.Instructions
    $steps = $code | Where-Object {$_.Operand -is [Mono.Cecil.MethodReference] -and $_.Operand.Name -eq 'get_Steps'}
    $format = $code | Where-Object {$_.Operand -is [Mono.Cecil.MethodReference] -and $_.Operand.DeclaringType.Name -eq 'DrawingFormatDialog'}
    $handlers = @($plan.Body.ExceptionHandlers)
    if (!$steps -or $handlers.Count -ne 2 -or @($format).Count -ne 2) { throw 'CAD plan penceresinin yapisi beklenenden farkli.' }
    $stop = $handlers[-1].HandlerEnd
    if ($stop.Operand -ne $null -or $stop.OpCode -ne [Mono.Cecil.Cil.OpCodes]::Ldarg_0) { throw 'CAD planinin islem siniri bulunamadi.' }
    $begin = $code.IndexOf($steps.Previous)
    $end = $code.IndexOf($stop)
    if ($begin -lt 1 -or $end -le $begin) { throw 'CAD plan islem araligi gecersiz.' }
    $plan.Body.ExceptionHandlers.Clear()
    for ($i = $end - 1; $i -ge $begin; $i--) { $code.RemoveAt($i) }

    foreach ($type in @($form) + @($form.NestedTypes)) {
        foreach ($method in $type.Methods | Where-Object HasBody) {
            foreach ($instruction in $method.Body.Instructions) {
                if ($instruction.OpCode -eq [Mono.Cecil.Cil.OpCodes]::Ldstr -and
                    $instruction.Operand -like 'Uygula anında açık olan*kaydedilmiş parçadan*teknik resim taslağı*') {
                    $instruction.Operand = 'Kaydedilmis parcadan veya montajdan Pronom A4 antetli teknik resim taslagi olustur.'
                }
            }
        }
    }
    $module.Write($Addin)
} finally {
    $library.Dispose()
    $module.Dispose()
}
