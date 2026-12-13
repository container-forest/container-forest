import { useTranslation } from "react-i18next";
import { Loader2Icon } from "@/components/icons";
import { type PillTone, StatePill } from "@/components/layout/state-pill";
import { type DeploymentStatus, isFinished } from "@/features/stacks/model";

const tone: Record<DeploymentStatus, PillTone> = {
  Queued: "primary",
  Running: "primary",
  Succeeded: "ok",
  Failed: "bad",
  Cancelled: "idle",
};

/** A deployment's state as a soft pill: a dot when it finished, a spinner while it runs. */
export function DeploymentStatusBadge({ status }: { status: DeploymentStatus }) {
  const { t } = useTranslation();
  const finished = isFinished(status);

  return (
    <StatePill tone={tone[status]} dot={finished}>
      {!finished && <Loader2Icon aria-hidden className="size-3.5 animate-spin" />}
      {t(`deployments.status.${status}`)}
    </StatePill>
  );
}
