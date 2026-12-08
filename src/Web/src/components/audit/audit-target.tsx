import { useQuery } from "@tanstack/react-query";
import { Link } from "@tanstack/react-router";
import { environmentsQuery } from "@/api/queries";
import { type AuditEntry, targetLink } from "@/features/audit/model";
import { slugOf } from "@/features/navigation/paths";

/** The target's name, linked to its page when it has one. */
export function AuditTarget({ entry }: { entry: AuditEntry }) {
  const { data: environments } = useQuery(environmentsQuery);
  const link = targetLink(entry, (id) => slugOf(environments, id));
  const name = entry.targetName ?? entry.targetId;
  if (!name) {
    return null;
  }

  const kind = entry.targetKind === "File" ? "font-mono break-all" : "break-words";
  return link ? (
    <Link {...link} className={`${kind} font-medium hover:underline`}>
      {name}
    </Link>
  ) : (
    <span className={kind}>{name}</span>
  );
}
