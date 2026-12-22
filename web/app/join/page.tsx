"use client";

import { useEffect, useState } from "react";
import { useRouter } from "next/navigation";
import { api } from "@/lib/api";
import { failMessage } from "@/lib/feedback";

export default function JoinHouseholdPage() {
  const router = useRouter();
  const [token, setToken] = useState<string>("");
  const [status, setStatus] = useState<"checking" | "ready" | "joining" | "done" | "error">("checking");
  const [message, setMessage] = useState<string>("");

  useEffect(() => {
    const params = new URLSearchParams(window.location.search);
    const t = params.get("token")?.trim() ?? "";
    setToken(t);

    if (!t) {
      setStatus("error");
      setMessage("Missing household invite token. Ask the workspace owner for a valid invite link.");
      return;
    }

    void api.me()
      .then((me) => {
        if (!me.authenticated) {
          const next = encodeURIComponent(`/join?token=${t}`);
          router.replace(`/login?next=${next}`);
          return;
        }
        setStatus("ready");
      })
      .catch(() => {
        const next = encodeURIComponent(`/join?token=${t}`);
        router.replace(`/login?next=${next}`);
      });
  }, [router]);

  async function confirmJoin() {
    setStatus("joining");
    try {
      const res = await api.joinHousehold(token);
      setStatus("done");
      setMessage(res.message);
      setTimeout(() => router.replace("/household"), 1200);
    } catch (err) {
      setStatus("error");
      setMessage(failMessage(err));
    }
  }

  return (
    <div className="auth" style={{ minHeight: "100vh", display: "flex", alignItems: "center", justifyContent: "center", padding: "1.5rem" }}>
      <div className="card auth-card stack" style={{ maxWidth: "460px", width: "100%", padding: "2rem", textAlign: "center" }}>
        <h1 style={{ fontSize: "1.65rem", margin: 0 }}>Join Household Workspace</h1>
        {status === "checking" && <p className="lede">Verifying invite link…</p>}
        {status === "ready" && (
          <>
            <p className="sentence">
              You have been invited to share a joint Finance OS household ledger. Once you join, you and the workspace owner share accounts, envelopes, and real-time attribution.
            </p>
            <button type="button" className="btn" onClick={() => void confirmJoin()}>
              Accept Invite & Join Household
            </button>
            <button type="button" className="btn ghost" onClick={() => router.replace("/")}>
              Cancel
            </button>
          </>
        )}
        {status === "joining" && <p className="lede">Connecting your account to the household…</p>}
        {status === "done" && <p className="sentence" style={{ color: "var(--accent)" }}>{message}</p>}
        {status === "error" && (
          <>
            <p className="error">{message}</p>
            <button type="button" className="btn ghost" onClick={() => router.replace("/household")}>
              Go to Household Settings
            </button>
          </>
        )}
      </div>
    </div>
  );
}
