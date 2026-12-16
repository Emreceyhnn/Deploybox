import { z } from "zod";

// DNS label: starts/ends alphanumeric, hyphens only inside, 3-63 chars.
export const SUBDOMAIN_PATTERN = /^[a-z0-9](?:[a-z0-9-]{1,61}[a-z0-9])$/;

// Names that must never be claimable by a tenant: the platform's own hosts,
// other apps served by the same gateway, infra container names, and common
// sensitive labels. A tenant owning one of these could overwrite another
// site's nginx vhost or collide with an infra container name.
export const RESERVED_SUBDOMAINS = new Set([
  "www", "api", "admin", "app", "mail", "smtp", "ftp", "ns1", "ns2", "cdn", "static",
  "status", "docs", "blog", "auth", "login", "dashboard", "default", "localhost",
  "deploybox", "client", "orchestrator", "gateway", "nginx", "redis", "postgres", "db",
  "documind", "fintransfer", "logitrack", "randevum", "randevum-pet", "watchlight",
]);

export function isReservedSubdomain(value: string) {
  const v = value.toLowerCase();
  if (RESERVED_SUBDOMAINS.has(v)) return true;
  // Prefix-reserve infra/app namespaces so e.g. "deploybox-staging" or
  // "randevum-api" can't shadow first-party hosts either.
  return [...RESERVED_SUBDOMAINS].some((r) => r.length >= 5 && v.startsWith(`${r}-`));
}

export const ENV_KEY_PATTERN = /^[A-Za-z_][A-Za-z0-9_]*$/;

export const addProjectSchema = z.object({
  // Single refine: a second refine would still run after the first one fails
  // (Zod runs all refinements), and an unguarded `new URL(value)` there would
  // throw out of safeParse() on user-supplied strings.
  githubRepo: z.string().max(300).refine((value) => {
    try {
      return new URL(value).hostname === "github.com";
    } catch {
      return false;
    }
  }),

  subdomain: z
    .string()
    .regex(SUBDOMAIN_PATTERN, "Lowercase letters, numbers and inner hyphens, 3-63 chars.")
    .refine((v) => !isReservedSubdomain(v), {
      message: "This subdomain is reserved.",
    }),

  // Custom domains are not routed by the orchestrator yet; accept only a
  // sane hostname so nothing hostile is stored/rendered as a link.
  customDomain: z
    .string()
    .max(253)
    .regex(/^(?=.{1,253}$)([a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?\.)+[a-z]{2,63}$/i)
    .optional(),

  containerPort: z.number().int().min(1).max(65535),

  envVars: z.string().max(64 * 1024).optional(),

  isActive: z.boolean().default(true),
});

export const envVarKeySchema = z.string().min(1).max(255).regex(ENV_KEY_PATTERN, "Invalid env var name.");
// Values become one `KEY=VALUE` line; a newline would inject extra variables.
export const envVarValueSchema = z
  .string()
  .max(32 * 1024)
  .refine((v) => !/[\r\n\0]/.test(v), "Value must be a single line.");
