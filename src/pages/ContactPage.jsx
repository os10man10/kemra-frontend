import { useEffect, useState } from "react";
import { FaFacebookF, FaInstagram, FaTiktok, FaWhatsapp } from "react-icons/fa6";
import { isValidSupportEmail, isWebUrl } from "./Admin/adminStoreSettings";
import { emptyServerStoreSettings, getPublicStoreSettings } from "../services/storeSettings";
import "./ContactPage.css";

const channelDefinitions = [
  {
    key: "instagram",
    name: "Instagram",
    detail: "Follow our story",
    icon: <FaInstagram aria-hidden="true" />,
  },
  {
    key: "facebook",
    name: "Facebook",
    detail: "Find Kemra on Facebook",
    icon: <FaFacebookF aria-hidden="true" />,
  },
  {
    key: "whatsapp",
    name: "WhatsApp",
    detail: "Chat with our team",
    icon: <FaWhatsapp aria-hidden="true" />,
  },
  {
    key: "tiktok",
    name: "TikTok",
    detail: "Behind the scenes",
    icon: <FaTiktok aria-hidden="true" />,
  },
];

function ContactPage() {
  const [settings, setSettings] = useState(emptyServerStoreSettings);
  const [formMessage, setFormMessage] = useState(null);
  const [settingsUnavailable, setSettingsUnavailable] = useState(false);

  useEffect(() => {
    const controller = new AbortController();
    getPublicStoreSettings({ signal: controller.signal })
      .then((saved) => { if (!controller.signal.aborted) setSettings(saved); })
      .catch((error) => { if (!controller.signal.aborted && error.name !== "AbortError") setSettingsUnavailable(true); });
    return () => controller.abort();
  }, []);

  const contactChannels = channelDefinitions
    .map((channel) => ({ ...channel, href: settings.socials?.[channel.key] }))
    .filter((channel) => Boolean(channel.href) && isWebUrl(channel.href));

  const handleSubmit = (event) => {
    event.preventDefault();
    setFormMessage(null);
    if (!isValidSupportEmail(settings.supportEmail)) {
      setFormMessage("A valid support email address must be configured before opening a message.");
      return;
    }

    const form = new FormData(event.currentTarget);
    const name = String(form.get("name") ?? "");
    const email = String(form.get("email") ?? "");
    const subject = String(form.get("subject") ?? "").trim() || "Kemra website inquiry";
    const message = String(form.get("message") ?? "");
    const body = `Name: ${name}\nEmail: ${email}\n\n${message}`;
    // Manual query construction uses percent-encoding; URLSearchParams would emit '+' for spaces.
    const mailto = `mailto:${settings.supportEmail}`
      + `?subject=${encodeURIComponent(subject)}`
      + `&body=${encodeURIComponent(body)}`;
    window.location.assign(mailto);
  };

  return (
    <section className="contact-page" id="contact" aria-labelledby="contact-title">
      <div className="contact-page__inner">
        <div className="contact-page__intro">
          <p className="contact-page__eyebrow">We’d love to hear from you</p>
          <h1 id="contact-title">Let’s talk.</h1>
          <p className="contact-page__description">
            Questions about a collection or an order? Reach out to Kemra through the channel that suits you.
          </p>

          <div className="contact-page__divider" />
          <h2 className="contact-page__channels-title">Connect with Kemra</h2>
          {settingsUnavailable && <p className="contact-form__error" role="status">Contact settings are temporarily unavailable.</p>}
          <div className="contact-channels">
            {contactChannels.map((channel) => (
              <a
                className="contact-channel"
                href={channel.href}
                key={channel.name}
                target="_blank"
                rel="noopener noreferrer"
                aria-label={`${channel.name}: ${channel.detail}`}
              >
                <span className="contact-channel__icon">{channel.icon}</span>
                <span className="contact-channel__copy">
                  <strong>{channel.name}</strong>
                  <small>{channel.detail}</small>
                </span>
                <span className="contact-channel__arrow" aria-hidden="true">↗</span>
              </a>
            ))}
          </div>
          <p className="contact-page__signature">A modern connection, rooted in an ancient story.</p>
        </div>

        <form className="contact-form" onSubmit={handleSubmit}>
          <div className="contact-form__heading">
            <h2>Send us a message</h2>
            <p>Your email app will open with your message ready to send.</p>
          </div>

          <div className="contact-form__fields">
            <label className="contact-field">
              <span>Your name</span>
              <input name="name" type="text" autoComplete="name" placeholder="Enter your name" required />
            </label>
            <label className="contact-field">
              <span>Email address</span>
              <input name="email" type="email" autoComplete="email" placeholder="you@example.com" required />
            </label>
            <label className="contact-field contact-field--full">
              <span>Subject</span>
              <input name="subject" type="text" placeholder="What can we help you with?" required />
            </label>
            <label className="contact-field contact-field--full">
              <span>Your message</span>
              <textarea name="message" rows="5" placeholder="Tell us a little more..." required />
            </label>
          </div>

          {formMessage && <p className="contact-form__error" role="alert">{formMessage}</p>}
          <button className="contact-form__submit" type="submit">
            Send message <span aria-hidden="true">→</span>
          </button>
        </form>
      </div>
      <div className="contact-page__footer" aria-hidden="true">
        <span>KEMRA · CRAFTED WITH MEANING</span>
        <span>EST. WITH ANCIENT SOUL</span>
      </div>
    </section>
  );
}

export default ContactPage;
