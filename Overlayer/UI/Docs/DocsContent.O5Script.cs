using Overlayer.Resource;

namespace Overlayer.UI.Docs;

internal static partial class DocsContent {
    private static DocChapter BuildO5Script() => new(
        "o5script",
        UIIcon.CodeBlock,
        null,
        Tr("DOCS_O5S_TITLE", "O5Script (.o5s) Tags"),
        Tr("DOCS_O5S_SUBTITLE", "Global tags written in O5Script, a small compiled language for values that change every frame"),
        DocSpecialKind.None,

        // 1. Files, Loading & Reload
        new DocSection(
            Tr("DOCS_O5S_SEC_FILES_TITLE", "Files, Loading & Reload"),
            Tr("DOCS_O5S_SEC_FILES_SUM", "Script location, tag registration, and reload behavior"),
            new DocParagraph(Tr(
                "DOCS_O5S_FILES_P1",
                "Overlayer loads every .o5s file in UserData/Overlayer/O5Script, including subfolders. Dot-folders are skipped. Each tag declaration becomes a global tag available to texts, Fx expressions, graphs, and JavaScript. Scripts are listed in the JS tab below the .js files, where Reload All and Auto Reload apply to both"
            )),
            new DocParagraph(Tr(
                "DOCS_O5S_FILES_P2",
                "A reload replaces only new, changed, and deleted files. Unchanged scripts keep their state. When an edited file fails to compile or its top-level code fails, the previous version stays active and the error is displayed on hover in the JS tab"
            )),
            new DocCode(
                Tr("DOCS_O5S_FILES_CODE_CAP", "Fps.o5s: registers {SmoothFps} and {FpsGrade}"),
                """
                con Mat = @("std.mat");
                sta shown = 0;

                tag SmoothFps => {
                    shown += (#Fps - shown) * 0.1;
                    Mat.round(shown)
                }

                tag FpsGrade => jmp #Fps {
                    0..30 => "LOW",
                    30..60 => "OK",
                    _ => "HIGH"
                };
                """,
                DocsHighlight.Mode.Plain
            ),
            new DocCallout(
                DocCalloutKind.Info,
                Tr("DOCS_O5S_FILES_CALLOUT_TITLE", "Name Conflicts and Packages"),
                Tr("DOCS_O5S_FILES_CALLOUT_TEXT", "An .o5s tag never replaces an existing tag. When the name is taken, the script reports an error and its tag stays unregistered until the name is free. .o5s files are not bundled into .o5cp packages")
            )
        ),

        // 2. Syntax Overview
        new DocSection(
            Tr("DOCS_O5S_SEC_SYNTAX_TITLE", "Syntax Overview"),
            Tr("DOCS_O5S_SEC_SYNTAX_SUM", "Declarations, control flow, and standard modules"),
            new DocTable(
                Tr("DOCS_O5S_SYNTAX_TBL_H1", "Syntax"),
                Tr("DOCS_O5S_SYNTAX_TBL_H2", "Purpose"),
                ("tag Name => expr;", Tr("DOCS_O5S_SYNTAX_R1", "Registers a tag. A { ... } block returns its last expression")),
                ("#Name", Tr("DOCS_O5S_SYNTAX_R2", "Reads another Overlayer tag that requires no arguments")),
                ("let / con / sta", Tr("DOCS_O5S_SYNTAX_R3", "Local variable / constant / variable that keeps its value between frames")),
                ("fun add(a, b) => a + b;", Tr("DOCS_O5S_SYNTAX_R4", "Function. A { ... } body returns with ret")),
                ("if / lf / el", Tr("DOCS_O5S_SYNTAX_R5", "Condition: if, else if, else. The ternary a ? b : c is also available")),
                ("jmp value { 1 => ..., _ => ... }", Tr("DOCS_O5S_SYNTAX_R6", "Matches values and ranges such as 0..60")),
                ("lop |i| 0..10 { ... }", Tr("DOCS_O5S_SYNTAX_R7", "Loop. out leaves it and skp continues with the next step")),
                ("\"BPM {#Name}\"", Tr("DOCS_O5S_SYNTAX_R8", "Inserts a value into a string. A string holds up to 256 bytes")),
                ("@(\"std.mat\")", Tr("DOCS_O5S_SYNTAX_R9", "Imports a module: std.mat, std.str, std.fmt, std.rng, std.nos, std.hsh, std.dbg"))
            ),
            new DocLink(
                Tr("DOCS_O5S_SYNTAX_LINK_PREFIX", "Full reference:"),
                Tr("DOCS_O5S_SYNTAX_LINK_LABEL", "O5Script Language Specification"),
                "https://github.com/modlist-org/O5Script/blob/main/SPEC.md"
            )
        ),

        // 3. Tag Types
        new DocSection(
            Tr("DOCS_O5S_SEC_TYPES_TITLE", "Tag Types"),
            Tr("DOCS_O5S_SEC_TYPES_SUM", "How values pass between Overlayer tags and scripts"),
            new DocParagraph(Tr(
                "DOCS_O5S_TYPES_P1",
                "A #Tag has the type of the Overlayer tag it names: numeric and bool tags are num, string and enum tags are str. Using one incorrectly, such as multiplying a str, is a compile error. Scripts are recompiled when the type of a tag they read changes"
            )),
            new DocTable(
                Tr("DOCS_O5S_TYPES_TBL_H1", "Script Result"),
                Tr("DOCS_O5S_TYPES_TBL_H2", "Behavior in Overlayer"),
                ("num", Tr("DOCS_O5S_TYPES_R1", "Accepts number formats such as {Name:0.00} and uses the native expression path")),
                ("str", Tr("DOCS_O5S_TYPES_R2", "Rendered as text. Number formats are rejected")),
                ("num / str", Tr("DOCS_O5S_TYPES_R3", "A tag that returns either type depending on the run is checked at runtime, and its expressions use V8"))
            )
        ),

        // 4. Evaluation & Errors
        new DocSection(
            Tr("DOCS_O5S_SEC_EVAL_TITLE", "Evaluation & Errors"),
            Tr("DOCS_O5S_SEC_EVAL_SUM", "Once-per-frame evaluation, execution limits, and failure handling"),
            new DocTable(
                Tr("DOCS_O5S_EVAL_TBL_H1", "Rule"),
                Tr("DOCS_O5S_EVAL_TBL_H2", "Details"),
                (Tr("DOCS_O5S_EVAL_K1", "Top-level code"), Tr("DOCS_O5S_EVAL_R1", "Runs once on load and initializes sta variables")),
                (Tr("DOCS_O5S_EVAL_K2", "Tag"), Tr("DOCS_O5S_EVAL_R2", "Runs at most once per frame, regardless of how many texts use it, and does not run while unused")),
                (Tr("DOCS_O5S_EVAL_K3", "Step limit"), Tr("DOCS_O5S_EVAL_R3", "100,000 instructions per tag. A tag that exceeds it pauses for 5 seconds")),
                (Tr("DOCS_O5S_EVAL_K4", "Repeated errors"), Tr("DOCS_O5S_EVAL_R4", "After 10 consecutive failures, the tag is retried every 250 ms")),
                (Tr("DOCS_O5S_EVAL_K5", "Recursion"), Tr("DOCS_O5S_EVAL_R5", "A tag that reads itself through other tags fails. A chain holds up to 32 tags")),
                ("Dbg.out(value)", Tr("DOCS_O5S_EVAL_R6", "Writes to the log. Consecutive identical output is logged once"))
            ),
            new DocCallout(
                DocCalloutKind.Info,
                Tr("DOCS_O5S_EVAL_CALLOUT_TITLE", "Failed Tags"),
                Tr("DOCS_O5S_EVAL_CALLOUT_TEXT", "A failed tag renders as empty text and counts as 0 in numeric expressions. The reason is logged once per series of failures and displayed in the JS tab")
            )
        )
    );
}
