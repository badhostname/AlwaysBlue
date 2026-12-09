function Resolve-AlwaysBlueChocolateyExpression {
    <#
        .SYNOPSIS
            The text a piece of an install script stands for, when it can be known without running the script.

        .DESCRIPTION
            A quoted string, a variable assigned a string earlier, $env:ChocolateyPackageVersion and the like, and
            "double-quoted" strings made only of those. Anything else (a command, an operator, an unknown variable)
            gives $null: the value is unknown, never guessed.
    #>
    [OutputType([System.String])]
    [CmdletBinding(SupportsShouldProcess = $false)]
    param (
        [Parameter(Mandatory = $true)]
        [AllowNull()]
        [System.Management.Automation.Language.Ast] $Ast,

        [Parameter(Mandatory = $true)]
        [System.Collections.IDictionary] $Variables
    )

    $node = $Ast
    for ($depth = 0; $depth -lt 8 -and $null -ne $node; $depth++) {
        if ($node -is [System.Management.Automation.Language.PipelineAst]) {
            if ($node.PipelineElements.Count -ne 1) { return $null }
            $node = $node.PipelineElements[0]
            continue
        }
        if ($node -is [System.Management.Automation.Language.CommandExpressionAst]) {
            if ($node.Redirections.Count -gt 0) { return $null }
            $node = $node.Expression
            continue
        }
        if ($node -is [System.Management.Automation.Language.ParenExpressionAst]) { $node = $node.Pipeline; continue }
        if ($node -is [System.Management.Automation.Language.SubExpressionAst]) {
            if ($node.SubExpression.Statements.Count -ne 1) { return $null }
            $node = $node.SubExpression.Statements[0]
            continue
        }
        break
    }
    if ($null -eq $node) { return $null }

    if ($node -is [System.Management.Automation.Language.StringConstantExpressionAst]) { return $node.Value }

    if ($node -is [System.Management.Automation.Language.VariableExpressionAst]) {
        $name = $node.VariablePath.UserPath.ToLowerInvariant()
        if ($Variables.Contains($name)) { return $Variables[$name] }
        return $null
    }

    if ($node -is [System.Management.Automation.Language.ExpandableStringExpressionAst]) {
        $text = $node.Value
        foreach ($nested in @($node.NestedExpressions)) {
            $value = Resolve-AlwaysBlueChocolateyExpression -Ast $nested -Variables $Variables
            if ($null -eq $value) { return $null }
            $text = $text.Replace($nested.Extent.Text, $value)
        }
        return $text
    }
    return $null
}
