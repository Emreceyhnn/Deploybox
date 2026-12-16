import { TRPCError } from "@trpc/server";
import { baseProcedure, middleware } from ".";
import { errorHandler } from "./middleware/errorHandler";
import { isAuthed } from "./middleware/isAuthed";

export const publicProcedure = baseProcedure.use(errorHandler);
export const protectedProcedure = baseProcedure.use(errorHandler).use(isAuthed);

// Playground/debug tooling. The /playground page is already blocked in
// production by proxy.ts, but the procedures behind it were still callable
// directly over /api/trpc — fail closed here too.
export const devOnlyProcedure = protectedProcedure.use(
  middleware(({ next }) => {
    if (process.env.NODE_ENV === "production") {
      throw new TRPCError({ code: "NOT_FOUND" });
    }
    return next();
  }),
);
