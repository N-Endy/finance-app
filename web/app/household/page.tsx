"use client";

import { FormEvent, useEffect, useState } from "react";
import { Shell, Card, ConfirmModal } from "@/components/ui";
import { api } from "@/lib/api";
import { failMessage } from "@/lib/feedback";
import type { HouseholdMember, HouseholdWorkspace } from "@/lib/types";

export default function HouseholdPage() {
  const [workspace, setWorkspace] = useState<HouseholdWorkspace | null>(null);
  const [tokenInput, setTokenInput] = useState("");
  const [copied, setCopied] = useState(false);
  const [memberToRemove, setMemberToRemove] = useState<HouseholdMember | null>(null);
  const [message, setMessage] = useState<string | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState<string | null>(null);

  async function load() {
    try {
      const ws = await api.householdWorkspace();
      setWorkspace(ws);
    } catch (err) {
      setError(failMessage(err));
    }
  }

  useEffect(() => {
    void load();
    if (typeof window !== "undefined") {
      const params = new URLSearchParams(window.location.search);
      const urlToken = params.get("token");
      if (urlToken) setTokenInput(urlToken);
    }
  }, []);

  async function handleCreateInvite() {
    setError(null);
    setMessage(null);
    setBusy("invite");
    try {
      await api.inviteHouseholdMember("Partner");
      await load();
      setMessage("New invite link generated! Share with your partner.");
    } catch (err) {
      setError(failMessage(err));
    } finally {
      setBusy(null);
    }
  }

  async function handleJoin(event: FormEvent) {
    event.preventDefault();
    if (!tokenInput.trim()) {
      setError("Please enter or paste an invite token.");
      return;
    }
    setError(null);
    setMessage(null);
    setBusy("join");
    try {
      const res = await api.joinHousehold(tokenInput.trim());
      await load();
      setMessage(res.message);
      setTokenInput("");
    } catch (err) {
      setError(failMessage(err));
    } finally {
      setBusy(null);
    }
  }

  async function confirmRemoveMember() {
    if (!memberToRemove) return;
    setError(null);
    setMessage(null);
    setBusy(`remove-${memberToRemove.userId}`);
    try {
      await api.removeHouseholdMember(memberToRemove.userId);
      setMessage(`Removed ${memberToRemove.displayName} from the household.`);
      setMemberToRemove(null);
      await load();
    } catch (err) {
      setError(failMessage(err));
    } finally {
      setBusy(null);
    }
  }

  function copyInviteLink() {
    if (!workspace?.activeInviteToken) return;
    const origin = typeof window !== "undefined" ? window.location.origin : "";
    const link = `${origin}/join?token=${workspace.activeInviteToken}`;
    void navigator.clipboard.writeText(link);
    setCopied(true);
    setTimeout(() => setCopied(false), 2500);
  }

  const isOwner = workspace?.myRole === "Owner";

  return (
    <Shell>
      <h1>Household Collaboration & Joint Ledger</h1>
      <p className="lede">
        Joint visibility across shared accounts, envelope budgets, and multi-member audit attribution.
      </p>

      {message && <p className="sentence">{message}</p>}
      {error && <p className="error">{error}</p>}

      {workspace && (
        <>
          <div style={{
            padding: "1.25rem 1.5rem",
            borderRadius: "10px",
            background: "rgba(30, 224, 135, 0.08)",
            border: "1px solid rgba(30, 224, 135, 0.25)",
            marginBottom: "1.25rem"
          }}>
            <div style={{ display: "flex", justifyContent: "space-between", alignItems: "center", flexWrap: "wrap", gap: "1rem" }}>
              <div>
                <div style={{ fontSize: "0.8rem", textTransform: "uppercase", letterSpacing: "0.05em", color: "var(--accent)", fontWeight: 600 }}>
                  Active Household Workspace
                </div>
                <div style={{ fontSize: "1.5rem", fontWeight: 700, marginTop: "0.2rem" }}>
                  {workspace.name}
                </div>
                <div style={{ fontSize: "0.85rem", color: "var(--muted)", marginTop: "0.25rem" }}>
                  Base Currency: <strong>{workspace.baseCurrency}</strong> · Your Role: <strong>{workspace.myRole}</strong>
                </div>
              </div>
              <span className="badge confirmed">
                {workspace.members.length} {workspace.members.length === 1 ? "Active Member" : "Active Members"}
              </span>
            </div>
          </div>

          <div className="grid two" style={{ gap: "1.25rem", alignItems: "start" }}>
            <Card title="Household Members">
              <p className="sentence" style={{ margin: "0 0 1rem", fontSize: "0.85rem" }}>
                Everyone in this workspace shares full visibility of accounts and budget envelopes.
              </p>
              <div style={{ display: "flex", flexDirection: "column", gap: "0.75rem" }}>
                {workspace.members.map((member) => (
                  <div
                    key={member.userId}
                    style={{
                      display: "flex",
                      justifyContent: "space-between",
                      alignItems: "center",
                      padding: "0.75rem 1rem",
                      borderRadius: "6px",
                      background: "rgba(0,0,0,0.2)",
                      border: "1px solid var(--line)"
                    }}
                  >
                    <div>
                      <div style={{ fontWeight: 600, fontSize: "0.95rem" }}>
                        {member.displayName}
                        <span className="badge" style={{ marginLeft: "0.5rem" }}>{member.role}</span>
                      </div>
                      <div style={{ fontSize: "0.78rem", color: "var(--muted)" }}>
                        {member.email} · Joined {new Date(member.joinedAtUtc).toLocaleDateString()}
                      </div>
                    </div>
                    {isOwner && member.role !== "Owner" && (
                      <button
                        type="button"
                        className="btn ghost"
                        disabled={busy === `remove-${member.userId}`}
                        onClick={() => setMemberToRemove(member)}
                        style={{ fontSize: "0.8rem", color: "var(--alert)", padding: "0.3rem 0.6rem" }}
                      >
                        Remove
                      </button>
                    )}
                  </div>
                ))}
              </div>
            </Card>

            <div style={{ display: "flex", flexDirection: "column", gap: "1.25rem" }}>
              {isOwner && (
                <Card title="Invite Your Partner">
                  <p className="sentence" style={{ margin: "0 0 0.8rem", fontSize: "0.85rem" }}>
                    Share this invite link or token with your partner. Links expire in 7 days.
                  </p>
                  {workspace.activeInviteToken ? (
                    <div className="stack" style={{ gap: "0.6rem" }}>
                      <div style={{
                        padding: "0.65rem 0.85rem",
                        background: "rgba(0,0,0,0.3)",
                        borderRadius: "6px",
                        border: "1px dashed var(--line)",
                        fontSize: "0.85rem",
                        wordBreak: "break-all",
                        fontFamily: "monospace"
                      }}>
                        {workspace.activeInviteToken}
                      </div>
                      <div className="row" style={{ gap: "0.5rem" }}>
                        <button type="button" className="btn" onClick={copyInviteLink}>
                          {copied ? "✓ Copied Link!" : "Copy Invite Link"}
                        </button>
                        <button type="button" className="btn ghost" disabled={busy === "invite"} onClick={() => void handleCreateInvite()}>
                          Rotate Code
                        </button>
                      </div>
                    </div>
                  ) : (
                    <button type="button" className="btn" disabled={busy === "invite"} onClick={() => void handleCreateInvite()}>
                      {busy === "invite" ? "Generating…" : "Generate Partner Invite Link"}
                    </button>
                  )}
                </Card>
              )}

              <Card title="Join Another Household">
                <p className="sentence" style={{ margin: "0 0 0.8rem", fontSize: "0.85rem" }}>
                  Received an invite token from your partner? Paste it here to switch into their household workspace.
                </p>
                <form className="stack" onSubmit={handleJoin} style={{ gap: "0.6rem" }}>
                  <input
                    type="text"
                    value={tokenInput}
                    onChange={(e) => setTokenInput(e.target.value)}
                    placeholder="Paste 32-character invite token"
                  />
                  <button type="submit" className="btn" disabled={busy === "join" || !tokenInput.trim()}>
                    {busy === "join" ? "Joining Household…" : "Join Household"}
                  </button>
                </form>
              </Card>
            </div>
          </div>
        </>
      )}

      <ConfirmModal
        open={memberToRemove !== null}
        title={`Remove ${memberToRemove?.displayName ?? "member"}?`}
        message="They will lose access to this shared household ledger and revert to their own personal workspace."
        confirmLabel="Remove Member"
        danger
        busy={busy === `remove-${memberToRemove?.userId}`}
        onConfirm={() => void confirmRemoveMember()}
        onCancel={() => setMemberToRemove(null)}
      />
    </Shell>
  );
}
