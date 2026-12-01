using System;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace TransportX.WorldEditor.Serialization.Import;

/// <summary>
/// Validates and plans static unrolling for simple numeric <c>for</c> loops encountered
/// during legacy CSX script import.
/// </summary>
internal static class CsxLoopUnroller
{
    public const int MaxLoopIterations = 512;

    public readonly record struct UnrolledForPlan(
        string LoopVariableName,
        double StartValue,
        double StepValue,
        int IterationCount);

    public static bool TryPlanForLoop(
        ForStatementSyntax forStmt,
        ImportExpressionEvaluator evaluator,
        out UnrolledForPlan plan)
    {
        plan = default;

        if (forStmt.Declaration is null
            || forStmt.Declaration.Variables.Count != 1
            || forStmt.Initializers.Count != 0
            || forStmt.Incrementors.Count != 1
            || forStmt.Condition is not BinaryExpressionSyntax condition)
        {
            return false;
        }

        VariableDeclaratorSyntax loopVarDecl = forStmt.Declaration.Variables[0];
        string loopVarName = loopVarDecl.Identifier.ValueText;
        if (loopVarDecl.Initializer?.Value is not ExpressionSyntax initExpr
            || !evaluator.TryEvalDouble(initExpr, out double startVal))
        {
            return false;
        }

        if (condition.Left is not IdentifierNameSyntax condLeft
            || condLeft.Identifier.ValueText != loopVarName
            || !evaluator.TryEvalDouble(condition.Right, out double boundVal))
        {
            return false;
        }

        if (!TryExtractLoopStep(forStmt.Incrementors[0], loopVarName, evaluator, out double stepVal))
        {
            return false;
        }

        // Dry-run loop count so runaway/infinite loops cannot hang or exhaust memory
        double probe = startVal;
        int iterCount = 0;
        while (EvaluateCondition(condition, probe, boundVal))
        {
            iterCount++;
            if (MaxLoopIterations < iterCount)
            {
                return false;
            }

            probe += stepVal;
        }

        plan = new UnrolledForPlan(loopVarName, startVal, stepVal, iterCount);
        return true;
    }

    private static bool EvaluateCondition(BinaryExpressionSyntax condition, double current, double bound)
    {
        if (condition.IsKind(SyntaxKind.LessThanExpression))
        {
            return current < bound;
        }

        if (condition.IsKind(SyntaxKind.LessThanOrEqualExpression))
        {
            return current <= bound;
        }

        if (condition.IsKind(SyntaxKind.GreaterThanExpression))
        {
            return bound < current;
        }

        if (condition.IsKind(SyntaxKind.GreaterThanOrEqualExpression))
        {
            return bound <= current;
        }

        if (condition.IsKind(SyntaxKind.NotEqualsExpression))
        {
            return 1e-12 < double.Abs(current - bound);
        }

        return false;
    }

    private static bool TryExtractLoopStep(
        ExpressionSyntax incExpr,
        string loopVarName,
        ImportExpressionEvaluator evaluator,
        out double step)
    {
        step = 0.0;
        if (incExpr is PostfixUnaryExpressionSyntax post
            && post.Operand is IdentifierNameSyntax postId
            && postId.Identifier.ValueText == loopVarName)
        {
            if (post.IsKind(SyntaxKind.PostIncrementExpression))
            {
                step = 1.0;
                return true;
            }

            if (post.IsKind(SyntaxKind.PostDecrementExpression))
            {
                step = -1.0;
                return true;
            }
        }

        if (incExpr is PrefixUnaryExpressionSyntax pre
            && pre.Operand is IdentifierNameSyntax preId
            && preId.Identifier.ValueText == loopVarName)
        {
            if (pre.IsKind(SyntaxKind.PreIncrementExpression))
            {
                step = 1.0;
                return true;
            }

            if (pre.IsKind(SyntaxKind.PreDecrementExpression))
            {
                step = -1.0;
                return true;
            }
        }

        if (incExpr is AssignmentExpressionSyntax assign
            && assign.Left is IdentifierNameSyntax lhs
            && lhs.Identifier.ValueText == loopVarName)
        {
            if (assign.IsKind(SyntaxKind.AddAssignmentExpression)
                && evaluator.TryEvalDouble(assign.Right, out double addStep))
            {
                step = addStep;
                return 0.0 != step;
            }

            if (assign.IsKind(SyntaxKind.SubtractAssignmentExpression)
                && evaluator.TryEvalDouble(assign.Right, out double subStep))
            {
                step = -subStep;
                return 0.0 != step;
            }

            if (assign.IsKind(SyntaxKind.SimpleAssignmentExpression)
                && assign.Right is BinaryExpressionSyntax bin
                && bin.Left is IdentifierNameSyntax bLeft
                && bLeft.Identifier.ValueText == loopVarName
                && evaluator.TryEvalDouble(bin.Right, out double exprStep))
            {
                if (bin.IsKind(SyntaxKind.AddExpression))
                {
                    step = exprStep;
                    return 0.0 != step;
                }

                if (bin.IsKind(SyntaxKind.SubtractExpression))
                {
                    step = -exprStep;
                    return 0.0 != step;
                }
            }
        }

        return false;
    }
}
