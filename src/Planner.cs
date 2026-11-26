// Decision -> pad commands. The plan shape mirrors the template path of
// Hoiko's expansion (hard-drop placements): optional hold, rotations,
// horizontal steps, hard drop. Execution is closed-loop (Executor), so
// the plan is a target (rotation, anchor x) plus a first-pass sequence;
// the executor corrects from live memory before dropping.
using System;
using System.Collections.Generic;

namespace AttaxPpt
{
    public enum PadCommand
    {
        Hold,       // LeftBumper
        RotateCw,   // B button (rotation +1)
        RotateCcw,  // A button (rotation -1)
        MoveLeft,   // D-pad Left
        MoveRight,  // D-pad Right
        HardDrop,   // D-pad Up
    }

    public sealed class Plan
    {
        public bool UseHold;
        public int TargetRotation; // SRS 0..3
        public int TargetX;        // anchor coords (spawn anchor x = 3)
        public int Piece;          // MinoType actually placed (after hold swap)
        public List<PadCommand> Commands = new List<PadCommand>();
    }

    public static class CommandPlanner
    {
        public static Plan Plan(GameSnapshot s, Decision d)
        {
            var plan = new Plan();
            plan.UseHold = d.UsedHold;
            plan.TargetRotation = ((d.Rotation % 4) + 4) % 4;
            plan.TargetX = d.X;
            plan.Piece = d.Kind;

            if (d.UsedHold) plan.Commands.Add(PadCommand.Hold);

            // Rotations from spawn rotation 0: fewer presses wins.
            int cw = plan.TargetRotation;
            int ccw = (4 - plan.TargetRotation) % 4;
            if (cw <= ccw)
                for (int i = 0; i < cw; i++) plan.Commands.Add(PadCommand.RotateCw);
            else
                for (int i = 0; i < ccw; i++) plan.Commands.Add(PadCommand.RotateCcw);

            // Horizontal steps from spawn anchor x = 3.
            int dx = plan.TargetX - 3;
            for (int i = 0; i < Math.Abs(dx); i++)
                plan.Commands.Add(dx > 0 ? PadCommand.MoveRight : PadCommand.MoveLeft);

            plan.Commands.Add(PadCommand.HardDrop);
            return plan;
        }
    }
}
