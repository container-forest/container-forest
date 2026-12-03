import "@xterm/xterm/css/xterm.css";
import { FitAddon } from "@xterm/addon-fit";
import { Terminal } from "@xterm/xterm";
import { cn } from "cn";
import { useEffect, useRef, useState } from "react";
import { useTranslation } from "react-i18next";
import { Loader2Icon, TerminalIcon } from "@/components/icons";
import { Button } from "@/components/ui/button";
import { Checkbox } from "@/components/ui/checkbox";
import { Input } from "@/components/ui/input";
import { Label } from "@/components/ui/label";
import {
  DEFAULT_COMMAND,
  TERMINAL_SUBPROTOCOL,
  type TerminalMode,
  attachUrl,
  execUrl,
  inputFrame,
  parseCommand,
  parseServerFrame,
  refusalMessageKey,
  refusalStatus,
  resizeFrame,
  touchKeys,
  withControl,
} from "@/features/terminal/model";
import type { MessageKey } from "@/i18n";

type Status =
  | { kind: "idle" }
  | { kind: "connecting" }
  | { kind: "open"; attach: boolean }
  | { kind: "exited"; exitCode: number | null }
  | { kind: "closed" }
  | { kind: "refused"; key: MessageKey; detail: string }
  | { kind: "lost"; detail: string };

/** The panel's terminal is dark in both themes, like most terminals: programs pick their colours for a dark background. */
const theme = {
  background: "#16181d",
  foreground: "#e6e6e6",
  cursor: "#e6e6e6",
  selectionBackground: "#3a3f4b",
};

/**
 * An exec session in a container, or attach to its main process (ADR-0022), in xterm.js. Nothing starts until the user
 * presses Connect: every session goes to the audit log. Its content stays in the browser's memory only.
 */
export function ContainerTerminal({
  environmentId,
  containerId,
  modes,
  canType,
}: {
  environmentId: string;
  containerId: string;
  /** What the user may open: exec, attach, or both. */
  modes: readonly TerminalMode[];
  /** Whether attach may take input (Editor, `canExec`); otherwise it is read-only. */
  canType: boolean;
}) {
  const { t } = useTranslation();
  const host = useRef<HTMLDivElement>(null);
  const terminal = useRef<Terminal>(null);
  const fit = useRef<FitAddon>(null);
  const socket = useRef<WebSocket>(null);
  const control = useRef(false);
  const closedByUser = useRef(false);
  // Whether the open session takes keys and sizes: exec, or attach with input.
  const typing = useRef(false);
  const [mode, setMode] = useState<TerminalMode>(modes[0] ?? "attach");
  const [attachInput, setAttachInput] = useState(false);
  const [status, setStatus] = useState<Status>({ kind: "idle" });
  const [command, setCommand] = useState("");
  const [user, setUser] = useState("");
  const [ctrl, setCtrl] = useState(false);

  const send = (data: string) => {
    const open = socket.current;
    if (open?.readyState !== WebSocket.OPEN || !typing.current) {
      return;
    }

    if (control.current) {
      control.current = false;
      setCtrl(false);
      data = withControl(data);
    }

    open.send(inputFrame(data));
  };

  // The xterm instance lives as long as the screen; sessions come and go in it.
  useEffect(() => {
    const element = host.current;
    if (element === null) {
      return;
    }

    const term = new Terminal({
      fontFamily: '"JetBrains Mono Variable", monospace',
      fontSize: 13,
      cursorBlink: true,
      scrollback: 5000,
      theme,
    });
    const fitAddon = new FitAddon();
    term.loadAddon(fitAddon);
    term.open(element);
    fitAddon.fit();
    terminal.current = term;
    fit.current = fitAddon;

    const data = term.onData(send);
    const resize = term.onResize(({ cols, rows }) => {
      if (socket.current?.readyState === WebSocket.OPEN && typing.current) {
        socket.current.send(resizeFrame(cols, rows));
      }
    });
    const observer = new ResizeObserver(() => fitAddon.fit());
    observer.observe(element);

    return () => {
      observer.disconnect();
      data.dispose();
      resize.dispose();
      socket.current?.close();
      socket.current = null;
      term.dispose();
      terminal.current = null;
    };
    // `send` reads refs only.
  }, []);

  const connect = () => {
    const term = terminal.current;
    if (term === null) {
      return;
    }

    socket.current?.close();
    closedByUser.current = false;
    term.reset();
    term.options.convertEol = false;
    fit.current?.fit();
    const typed = parseCommand(command);
    const withInput = mode === "exec" || (attachInput && canType);
    typing.current = withInput;
    term.options.disableStdin = !withInput;
    const url =
      mode === "exec"
        ? execUrl(window.location, environmentId, containerId, {
            command: typed.length > 0 ? typed : DEFAULT_COMMAND,
            user: user.trim(),
            cols: term.cols,
            rows: term.rows,
          })
        : attachUrl(window.location, environmentId, containerId, { input: withInput, cols: term.cols, rows: term.rows });
    const ws = new WebSocket(url, [TERMINAL_SUBPROTOCOL]);
    ws.binaryType = "arraybuffer";
    socket.current = ws;
    setStatus({ kind: "connecting" });

    let exited: number | null | undefined;
    let error = "";
    ws.onopen = () => {
      setStatus({ kind: "open", attach: mode === "attach" });
      term.focus();
    };
    ws.onmessage = (event: MessageEvent<ArrayBuffer | string>) => {
      if (typeof event.data === "string") {
        return;
      }

      const message = parseServerFrame(event.data);
      switch (message.kind) {
        case "output":
          term.write(message.data);
          break;
        case "exit":
          exited = message.exitCode;
          break;
        case "error":
          error = message.message;
          break;
        case "started":
          // Without a TTY the process ends lines with a bare \n, which a real terminal's driver turns into \r\n.
          term.options.convertEol = !message.tty;
          break;
      }
    };
    ws.onclose = (event) => {
      if (socket.current !== ws) {
        return;
      }

      socket.current = null;
      const refused = refusalStatus(event.code);
      if (refused !== null) {
        setStatus({ kind: "refused", key: refusalMessageKey(refused), detail: error });
      } else if (exited !== undefined) {
        setStatus({ kind: "exited", exitCode: exited });
      } else if (closedByUser.current) {
        setStatus({ kind: "closed" });
      } else {
        setStatus({ kind: "lost", detail: error });
      }
    };
  };

  const disconnect = () => {
    closedByUser.current = true;
    socket.current?.close();
  };

  const busy = status.kind === "connecting" || status.kind === "open";
  const canSend = status.kind === "open" && typing.current;

  return (
    <div className="grid gap-3">
      {modes.length > 1 && (
        <div role="group" aria-label={t("terminal.mode")} className="flex gap-1.5">
          {modes.map((m) => (
            <Button
              key={m}
              type="button"
              size="sm"
              variant={mode === m ? "default" : "outline"}
              aria-pressed={mode === m}
              disabled={busy}
              onClick={() => setMode(m)}
            >
              {t(m === "exec" ? "terminal.modes.exec" : "terminal.modes.attach")}
            </Button>
          ))}
        </div>
      )}
      {mode === "attach" && <p className="text-muted-foreground text-sm">{t("terminal.attachHint")}</p>}
      <form
        className="flex flex-wrap items-end gap-3"
        onSubmit={(event) => {
          event.preventDefault();
          if (!busy) {
            connect();
          }
        }}
      >
        {mode === "exec" ? (
          <>
            <div className="grid min-w-48 flex-1 gap-1.5">
              <Label htmlFor="terminal-command">{t("terminal.command")}</Label>
              <Input
                id="terminal-command"
                className="font-mono"
                value={command}
                placeholder={t("terminal.commandPlaceholder")}
                disabled={busy}
                autoComplete="off"
                spellCheck={false}
                onChange={(event) => setCommand(event.target.value)}
              />
            </div>
            <div className="grid w-48 gap-1.5">
              <Label htmlFor="terminal-user">{t("terminal.user")}</Label>
              <Input
                id="terminal-user"
                className="font-mono"
                value={user}
                placeholder={t("terminal.userPlaceholder")}
                disabled={busy}
                autoComplete="off"
                spellCheck={false}
                onChange={(event) => setUser(event.target.value)}
              />
            </div>
          </>
        ) : (
          <div className="flex min-h-9 flex-1 items-center gap-2">
            {canType ? (
              <>
                <Checkbox
                  id="terminal-attach-input"
                  checked={attachInput}
                  disabled={busy}
                  onCheckedChange={(checked) => setAttachInput(checked === true)}
                />
                <Label htmlFor="terminal-attach-input" className="font-normal">
                  {t("terminal.attachInput")}
                </Label>
              </>
            ) : (
              <p className="text-muted-foreground text-sm">{t("terminal.attachReadOnly")}</p>
            )}
          </div>
        )}
        {busy ? (
          <Button type="button" variant="outline" onClick={disconnect}>
            {status.kind === "connecting" && <Loader2Icon className="animate-spin" />}
            {t("terminal.disconnect")}
          </Button>
        ) : (
          <Button type="submit">
            <TerminalIcon />
            {status.kind === "idle" ? t("terminal.connect") : t("terminal.reconnect")}
          </Button>
        )}
      </form>

      <StatusLine status={status} />

      <div
        ref={host}
        className={cn("h-[60vh] min-h-64 overflow-hidden rounded-md border p-2", status.kind === "idle" && "opacity-60")}
        style={{ background: theme.background }}
      />

      {/* Keys a phone keyboard lacks; they only matter while a session is open. */}
      <div className="flex flex-wrap gap-1.5 md:hidden" aria-label={t("terminal.keys")}>
        <Button
          type="button"
          size="sm"
          variant={ctrl ? "default" : "outline"}
          className="font-mono"
          aria-pressed={ctrl}
          disabled={!canSend}
          onClick={() => {
            control.current = !control.current;
            setCtrl(control.current);
            terminal.current?.focus();
          }}
        >
          Ctrl
        </Button>
        {touchKeys.map((key) => (
          <Button
            key={key.id}
            type="button"
            size="sm"
            variant="outline"
            className="font-mono"
            disabled={!canSend}
            onClick={() => {
              send(key.data);
              terminal.current?.focus();
            }}
          >
            {key.label}
          </Button>
        ))}
      </div>
    </div>
  );
}

function StatusLine({ status }: { status: Status }) {
  const { t } = useTranslation();
  switch (status.kind) {
    case "idle":
      return <p className="text-muted-foreground text-sm">{t("terminal.idle")}</p>;
    case "connecting":
      return <p className="text-muted-foreground text-sm">{t("terminal.connecting")}</p>;
    case "open":
      return <p className="text-muted-foreground text-sm">{t(status.attach ? "terminal.openAttach" : "terminal.open")}</p>;
    case "exited":
      return (
        <p role="status" className="text-muted-foreground text-sm">
          {status.exitCode === null ? t("terminal.exitedUnknown") : t("terminal.exited", { code: status.exitCode })}
        </p>
      );
    case "closed":
      return (
        <p role="status" className="text-muted-foreground text-sm">
          {t("terminal.closed")}
        </p>
      );
    case "refused":
      return (
        <div role="alert" className="text-destructive text-sm">
          <p>{t(status.key)}</p>
          {status.detail && <p className="font-mono text-xs">{status.detail}</p>}
        </div>
      );
    case "lost":
      return (
        <div role="alert" className="text-destructive text-sm">
          <p>{t("terminal.lost")}</p>
          {status.detail && <p className="font-mono text-xs">{status.detail}</p>}
        </div>
      );
  }
}
