// Persistent footer. The exact disclaimer text is required by the
// watchdog-for-ring skill: Watchdog is an independent project, not endorsed by
// Ring. Do not change the wording.

export function Footer() {
  return (
    <footer className="wd-footer">
      <p>Watchdog is an independent project and is not endorsed by Ring.</p>
      <nav className="wd-footer-links" aria-label="Legal and support">
        <a href="/privacy">Privacy</a>
        <a href="/terms">Terms</a>
        <a href="/support">Support</a>
      </nav>
    </footer>
  )
}

export default Footer
