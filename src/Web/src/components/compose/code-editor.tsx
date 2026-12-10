import { defaultKeymap, history, historyKeymap, indentWithTab } from "@codemirror/commands";
import { json as jsonLanguage } from "@codemirror/lang-json";
import { yaml as yamlLanguage } from "@codemirror/lang-yaml";
import { HighlightStyle, bracketMatching, indentOnInput, syntaxHighlighting } from "@codemirror/language";
import { highlightSelectionMatches, search, searchKeymap } from "@codemirror/search";
import { Compartment, EditorState } from "@codemirror/state";
import {
  EditorView,
  drawSelection,
  highlightActiveLine,
  highlightActiveLineGutter,
  keymap,
  lineNumbers,
  placeholder as placeholderText,
} from "@codemirror/view";
import { tags } from "@lezer/highlight";
import { useEffect, useRef } from "react";
import type { CodeLanguage } from "@/features/compose/model";

function languageSupport(language: CodeLanguage | undefined) {
  if (language === "yaml") return yamlLanguage();
  if (language === "json") return jsonLanguage();
  return [];
}

/** The panel's colours for YAML and JSON, as the read-only viewer shows them (`tokenClass` in compose-files). */
const highlight = HighlightStyle.define([
  { tag: [tags.propertyName, tags.definition(tags.propertyName)], color: "var(--primary)" },
  { tag: tags.comment, color: "var(--muted-foreground)", fontStyle: "italic" },
  { tag: [tags.string, tags.special(tags.string)], color: "var(--ok)" },
  { tag: [tags.number, tags.bool, tags.null, tags.keyword], color: "var(--warn)" },
  { tag: [tags.punctuation, tags.separator, tags.squareBracket, tags.brace, tags.meta], color: "var(--muted-foreground)" },
  { tag: [tags.labelName, tags.typeName], color: "var(--primary)" },
]);

const theme = EditorView.theme({
  "&": {
    backgroundColor: "var(--background)",
    color: "var(--foreground)",
    fontSize: "12.5px",
    borderRadius: "calc(var(--radius) * 0.8)",
    border: "1px solid var(--input)",
  },
  "&.cm-focused": { outline: "none", borderColor: "var(--ring)", boxShadow: "0 0 0 3px color-mix(in oklab, var(--ring) 50%, transparent)" },
  ".cm-scroller": { fontFamily: "var(--font-mono)", lineHeight: "20px", minHeight: "16rem", maxHeight: "70vh" },
  ".cm-content": { caretColor: "var(--foreground)", padding: "6px 0" },
  ".cm-cursor, .cm-dropCursor": { borderLeftColor: "var(--foreground)" },
  ".cm-gutters": {
    backgroundColor: "color-mix(in oklab, var(--muted) 40%, transparent)",
    color: "color-mix(in oklab, var(--muted-foreground) 70%, transparent)",
    borderRight: "1px solid var(--border)",
  },
  ".cm-activeLine": { backgroundColor: "color-mix(in oklab, var(--primary) 6%, transparent)" },
  ".cm-activeLineGutter": { backgroundColor: "color-mix(in oklab, var(--primary) 10%, transparent)" },
  "&.cm-focused > .cm-scroller > .cm-selectionLayer .cm-selectionBackground, .cm-selectionBackground, ::selection": {
    backgroundColor: "color-mix(in oklab, var(--primary) 25%, transparent) !important",
  },
  ".cm-selectionMatch": { backgroundColor: "color-mix(in oklab, var(--warn) 18%, transparent)" },
  ".cm-searchMatch": { backgroundColor: "color-mix(in oklab, var(--warn) 25%, transparent)" },
  ".cm-panels": { backgroundColor: "var(--card)", color: "var(--foreground)", borderColor: "var(--border)" },
  ".cm-panels input, .cm-panels button": { fontFamily: "var(--font-sans)", fontSize: "12px" },
  ".cm-placeholder": { color: "var(--muted-foreground)" },
});

export interface CodeEditorProps {
  value: string;
  onChange: (value: string) => void;
  /** YAML or JSON colours and indentation; plain text otherwise. */
  language?: CodeLanguage;
  ariaLabel: string;
  placeholder?: string;
  autoFocus?: boolean;
}

/**
 * A CodeMirror 6 editor for one text file: line numbers, history, search (Ctrl/Cmd-F), Tab indents, and YAML
 * or JSON colours by the file's extension. Long lines wrap: nothing scrolls sideways. Loaded on demand (`LazyCodeEditor`).
 */
export default function CodeEditor({ value, onChange, language: code, ariaLabel, placeholder, autoFocus }: CodeEditorProps) {
  const host = useRef<HTMLDivElement>(null);
  const view = useRef<EditorView>(undefined);
  const changed = useRef(onChange);
  changed.current = onChange;
  const language = useRef(new Compartment());

  useEffect(() => {
    const editor = new EditorView({
      parent: host.current!,
      state: EditorState.create({
        doc: value,
        extensions: [
          lineNumbers(),
          highlightActiveLineGutter(),
          highlightActiveLine(),
          history(),
          drawSelection(),
          indentOnInput(),
          bracketMatching(),
          highlightSelectionMatches(),
          search({ top: true }),
          syntaxHighlighting(highlight),
          language.current.of(languageSupport(code)),
          EditorView.lineWrapping,
          EditorState.tabSize.of(2),
          // A file with Windows line ends keeps them: CodeMirror would otherwise write it back with \n.
          value.includes("\r\n") ? EditorState.lineSeparator.of("\r\n") : [],
          keymap.of([...defaultKeymap, ...historyKeymap, ...searchKeymap, indentWithTab]),
          EditorView.contentAttributes.of({ "aria-label": ariaLabel, spellcheck: "false", autocorrect: "off", autocapitalize: "off" }),
          placeholder ? placeholderText(placeholder) : [],
          theme,
          EditorView.updateListener.of((update) => {
            if (update.docChanged) changed.current(update.state.doc.toString());
          }),
        ],
      }),
    });
    view.current = editor;
    if (autoFocus) editor.focus();
    return () => {
      editor.destroy();
      view.current = undefined;
    };
    // The editor is made once; later values and the language are pushed in below.
  }, []);

  // A value set from outside (a discarded draft) replaces the document; the editor's own changes come back equal.
  useEffect(() => {
    const editor = view.current;
    if (editor && editor.state.doc.toString() !== value) {
      editor.dispatch({ changes: { from: 0, to: editor.state.doc.length, insert: value } });
    }
  }, [value]);

  useEffect(() => {
    view.current?.dispatch({ effects: language.current.reconfigure(languageSupport(code)) });
  }, [code]);

  return <div ref={host} className="min-w-0" />;
}
