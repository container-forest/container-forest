import { Link } from "@tanstack/react-router";
import { useState } from "react";
import { useTranslation } from "react-i18next";
import { ChevronDownIcon, ChevronRightIcon, FileIcon, FolderIcon, FolderOpenIcon, KeyIcon } from "@/components/icons";
import { type PillTone, StatePill } from "@/components/layout/state-pill";
import {
  type LineNote,
  type StackFileKind,
  type Token,
  type TreeDirectory,
  type CodeLanguage,
  highlightLine,
  mountTone,
} from "@/features/compose/model";
import type { DraftState } from "@/features/compose/draft";
import { cn } from "@/lib/utils";

/** A link to a file of the Files view at the same commit. */
export type FileLink = (path: string) => { to: string; params: Record<string, string>; search: { path: string; commit?: string } };

const kindTones: Record<StackFileKind, PillTone> = {
  Text: "idle",
  Binary: "idle",
  TooLarge: "idle",
  Encrypted: "warn",
  Unencrypted: "bad",
};

export function FileKindPill({ kind }: { kind: StackFileKind }) {
  const { t } = useTranslation();
  return <StatePill tone={kindTones[kind]}>{t(`compose.kind.${kind}`)}</StatePill>;
}

/** How a file differs in the editor's draft, shown as a mark in the tree. */
export type FileMark = (path: string) => DraftState | undefined;

interface TreeProps {
  selected: string | undefined;
  link: FileLink;
  mark?: FileMark;
}

const markTones: Record<DraftState, string> = { modified: "text-warn", added: "text-ok", deleted: "text-bad" };

/** The stack directory as a tree; directories open on click, the open file's directories start open. */
export function FileTree({ root, ...props }: TreeProps & { root: TreeDirectory }) {
  return (
    <ul className="grid gap-px text-[13px]">
      <DirectoryItems directory={root} depth={0} {...props} />
    </ul>
  );
}

function DirectoryItems({ directory, depth, selected, link, mark }: TreeProps & { directory: TreeDirectory; depth: number }) {
  const { t } = useTranslation();
  return (
    <>
      {directory.directories.map((child) => (
        <DirectoryItem key={child.path} directory={child} depth={depth} selected={selected} link={link} mark={mark} />
      ))}
      {directory.files.map((file) => {
        const state = mark?.(file.path);
        return (
        <li key={file.path}>
          <Link
            {...link(file.path)}
            aria-current={file.path === selected ? "page" : undefined}
            className={cn(
              "hover:bg-muted flex min-w-0 items-center gap-1.5 rounded-md py-1 pr-2 font-mono",
              file.path === selected ? "bg-primary/15 text-foreground" : "text-muted-foreground hover:text-foreground",
            )}
            style={{ paddingLeft: `${0.5 + depth * 0.9}rem` }}
          >
            {file.kind === "Encrypted" || file.kind === "Unencrypted" ? (
              <KeyIcon className={cn("size-4 shrink-0", file.kind === "Unencrypted" ? "text-bad" : "text-warn")} />
            ) : (
              <FileIcon className="size-4 shrink-0" />
            )}
            <span className={cn("min-w-0 flex-1 wrap-anywhere", state === "deleted" && "line-through")}>
              {file.path.slice(file.path.lastIndexOf("/") + 1)}
            </span>
            {state && (
              <span className={cn("shrink-0 font-sans text-[11px] font-bold", markTones[state])} title={t(`compose.edit.state.${state}`)}>
                {t(`compose.edit.mark.${state}`)}
              </span>
            )}
          </Link>
        </li>
        );
      })}
    </>
  );
}

function DirectoryItem({ directory, depth, selected, link, mark }: TreeProps & { directory: TreeDirectory; depth: number }) {
  const [open, setOpen] = useState(() => selected === undefined || selected.startsWith(`${directory.path}/`) || depth === 0);
  return (
    <li>
      <button
        type="button"
        aria-expanded={open}
        onClick={() => setOpen(!open)}
        className="text-muted-foreground hover:text-foreground hover:bg-muted flex w-full min-w-0 items-center gap-1 rounded-md py-1 pr-2 text-left font-mono"
        style={{ paddingLeft: `${0.25 + depth * 0.9}rem` }}
      >
        {open ? <ChevronDownIcon className="size-4 shrink-0" /> : <ChevronRightIcon className="size-4 shrink-0" />}
        {open ? <FolderOpenIcon className="size-4 shrink-0" /> : <FolderIcon className="size-4 shrink-0" />}
        <span className="wrap-anywhere">{directory.name}</span>
      </button>
      {open && (
        <ul className="grid gap-px">
          <DirectoryItems directory={directory} depth={depth + 1} selected={selected} link={link} mark={mark} />
        </ul>
      )}
    </li>
  );
}

const tokenClass: Record<Token["kind"], string> = {
  key: "text-primary",
  comment: "text-muted-foreground italic",
  string: "text-ok",
  value: "text-foreground",
  punct: "text-muted-foreground",
  plain: "",
};

/**
 * A text file with line numbers. Lines wrap instead of scrolling sideways; YAML and JSON get colours, and the compose file's
 * lines get notes: what a line mounts (linked to the file in the repository) and the host names it serves.
 */
export function CodeView({
  text,
  language,
  notes,
  noteLink,
}: {
  text: string;
  language: CodeLanguage | undefined;
  notes?: Map<number, LineNote[]>;
  noteLink?: (note: LineNote) => ReturnType<FileLink> | undefined;
}) {
  const { t } = useTranslation();
  const lines = text.endsWith("\n") ? text.slice(0, -1).split("\n") : text.split("\n");
  return (
    <div className="bg-muted/40 overflow-hidden rounded-md border font-mono text-[12.5px] leading-5">
      <table className="w-full table-fixed border-collapse">
        <colgroup>
          <col className="w-[3.25rem]" />
          <col />
        </colgroup>
        <tbody>
          {lines.map((line, index) => {
            const number = index + 1;
            const lineNotes = notes?.get(number);
            return (
              <tr key={index} id={`L${number}`} className={cn(lineNotes && "bg-primary/[0.06]")}>
                <td className="text-muted-foreground/70 py-0 pr-3 text-right align-top tabular-nums select-none">{number}</td>
                <td className="py-0 pr-3 align-top whitespace-pre-wrap break-all">
                  {language
                    ? highlightLine(line.replace(/\r$/, ""), language).map((token, at) => (
                        <span key={at} className={tokenClass[token.kind]}>
                          {token.text}
                        </span>
                      ))
                    : line.replace(/\r$/, "") || " "}
                  {lineNotes?.map((note) => {
                    const link = noteLink?.(note);
                    const pill = (
                      <StatePill
                        tone={note.kind === "host" ? "primary" : mountTone(note.mountKind ?? "Volume")}
                        className="ml-2 align-[1px] font-sans text-[10.5px]"
                      >
                        {note.kind === "host" ? note.label : t(`compose.mountKind.${note.mountKind ?? "Volume"}`)}
                      </StatePill>
                    );
                    return link ? (
                      <Link key={note.label + note.kind} {...link} className="hover:opacity-80">
                        {pill}
                      </Link>
                    ) : (
                      <span key={note.label + note.kind}>{pill}</span>
                    );
                  })}
                </td>
              </tr>
            );
          })}
        </tbody>
      </table>
    </div>
  );
}

/** The size of a file for people: bytes, KiB or MiB. */
export function formatSize(bytes: number): string {
  if (bytes < 1024) return `${bytes} B`;
  if (bytes < 1024 * 1024) return `${(bytes / 1024).toFixed(1)} KiB`;
  return `${(bytes / 1024 / 1024).toFixed(1)} MiB`;
}

