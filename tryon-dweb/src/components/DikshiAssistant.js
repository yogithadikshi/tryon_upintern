import React, { useEffect, useRef, useState } from 'react';
import { PRICE_ON_REQUEST_LABEL } from '../data/jewellery';
import { assistantApi, resolveImageUrl } from '../services/api';

const COPY = {
  en: {
    subtitle: 'Jewellery shopping, in your language',
    intro: 'Ask about jewellery by style, metal, budget or who it is for.',
    placeholder: 'Type a message...',
    send: 'Send',
    close: 'Close chat',
    retry: 'Retry',
    loading: 'Finding jewellery for you...',
    resultCount: (shown, total) => `Showing ${shown} of ${total} matching products.`,
    priceOnRequest: PRICE_ON_REQUEST_LABEL,
    tryProduct: 'Try This Product',
    viewCollection: 'View in Collection',
    imageUnavailable: 'Image unavailable',
  },
  ta: {
    subtitle: 'உங்கள் மொழியில் நகை உதவி',
    intro: 'வகை, உலோகம், பட்ஜெட் அல்லது யாருக்கான நகை என்று கேளுங்கள்.',
    placeholder: 'செய்தியை எழுதுங்கள்...',
    send: 'அனுப்பு',
    close: 'அரட்டையை மூடு',
    retry: 'மீண்டும் முயற்சி',
    loading: 'உங்களுக்கான நகைகளைத் தேடுகிறேன்...',
    resultCount: (shown, total) => `${total} பொருட்களில் ${shown} மட்டும் காட்டப்படுகிறது.`,
    priceOnRequest: 'விலையை கேட்டு தெரிந்துகொள்ளவும்',
    tryProduct: 'இந்த நகையை முயற்சிக்கவும்',
    viewCollection: 'தொகுப்பில் பார்க்கவும்',
    imageUnavailable: 'படம் கிடைக்கவில்லை',
  },
  tl: {
    subtitle: 'Ungal language-la jewellery shopping',
    intro: 'Style, metal, budget illa yarukku nu solli jewellery pathi kelunga.',
    placeholder: 'Message type pannunga...',
    send: 'Anuppu',
    close: 'Chat close pannunga',
    retry: 'Meendum try pannunga',
    loading: 'Ungalukkaana jewellery theduren...',
    resultCount: (shown, total) => `${total} products-la ${shown} kaamikappadudhu.`,
    priceOnRequest: 'Vilai ketu therinjikonga',
    tryProduct: 'Indha jewellery try pannunga',
    viewCollection: 'Collection-la paarunga',
    imageUnavailable: 'Image kidaikkala',
  },
  hi: {
    subtitle: 'आपकी भाषा में आभूषण खरीदारी',
    intro: 'शैली, धातु, बजट या किसके लिए है—इसके बारे में पूछें।',
    placeholder: 'अपना संदेश लिखें...',
    send: 'भेजें',
    close: 'चैट बंद करें',
    retry: 'फिर से कोशिश करें',
    loading: 'आपके लिए आभूषण खोज रहे हैं...',
    resultCount: (shown, total) => `${total} में से ${shown} उत्पाद दिखाए जा रहे हैं।`,
    priceOnRequest: 'कीमत जानने के लिए पूछें',
    tryProduct: 'यह उत्पाद आज़माएँ',
    viewCollection: 'कलेक्शन में देखें',
    imageUnavailable: 'तस्वीर उपलब्ध नहीं है',
  },
};

function getLanguageKey(language, message = '') {
  const value = String(language || '').trim().toLowerCase();
  if (value === 'tl' || value.includes('tanglish')) return 'tl';
  if (
    value === 'ta' ||
    value.startsWith('ta-') ||
    value.includes('tamil') ||
    value.includes('தமிழ்')
  ) {
    const input = String(message || '');
    if (!/[\u0B80-\u0BFF]/.test(input) && /[a-z]/i.test(input)) return 'tl';
    return 'ta';
  }
  if (
    value === 'hi' ||
    value.startsWith('hi-') ||
    value.includes('hindi') ||
    value.includes('हिन्दी') ||
    value.includes('हिंदी')
  ) {
    return 'hi';
  }
  return 'en';
}

function getProductImage(product) {
  return (
    product.primaryImage ||
    product.images?.find((image) => image.isPrimary)?.imagePath ||
    product.images?.[0]?.imagePath ||
    null
  );
}

function formatProductPrice(price, priceOnRequestLabel) {
  if (price === null || price === undefined || price === '') {
    return priceOnRequestLabel;
  }
  const value = Number(price);
  if (!Number.isFinite(value)) return priceOnRequestLabel;
  return new Intl.NumberFormat('en-IN', {
    style: 'currency',
    currency: 'INR',
    maximumFractionDigits: 0,
  }).format(value);
}

function ProductCard({ product, labels, onTryProduct, onViewProduct }) {
  const imagePath = getProductImage(product);
  const imageUrl = imagePath ? resolveImageUrl(imagePath) : null;

  return (
    <article className="mt-3 overflow-hidden rounded-xl border border-white/10 bg-white/[0.06]">
      <div className="flex gap-3 p-3">
        {imageUrl ? (
          <img
            src={imageUrl}
            alt={product.productName}
            className="h-20 w-20 shrink-0 rounded-lg bg-[#050F21] object-contain p-1"
          />
        ) : (
          <div className="flex h-20 w-20 shrink-0 items-center justify-center rounded-lg bg-[#050F21] px-2 text-center text-xs text-[#B7C3D7]">
            {labels.imageUnavailable}
          </div>
        )}
        <div className="min-w-0 flex-1">
          <h3 className="line-clamp-2 text-sm font-semibold text-white">
            {product.productName}
          </h3>
          <p className="mt-1 text-xs text-[#B7C3D7]">
            {[product.category, product.metalType, product.gender].filter(Boolean).join(' · ')}
          </p>
          <p className="mt-1 text-sm font-semibold text-[#E5BE69]">
            {formatProductPrice(product.price, labels.priceOnRequest)}
          </p>
        </div>
      </div>
      <div className="grid grid-cols-2 gap-2 px-3 pb-3">
        <button
          type="button"
          onClick={() => onTryProduct(product)}
          className="rounded-lg bg-[#C88E24] px-2 py-2 text-xs font-semibold text-[#091933] transition hover:bg-[#D9A63F]"
        >
          {labels.tryProduct}
        </button>
        <button
          type="button"
          onClick={() => onViewProduct(product)}
          className="rounded-lg border border-[#C88E24]/60 px-2 py-2 text-xs font-semibold text-[#F1D18A] transition hover:bg-[#C88E24]/15"
        >
          {labels.viewCollection}
        </button>
      </div>
    </article>
  );
}

export default function DikshiAssistant({ onTryProduct, onViewProduct }) {
  const [isOpen, setIsOpen] = useState(false);
  const [input, setInput] = useState('');
  const [messages, setMessages] = useState([]);
  const [context, setContext] = useState(null);
  const [language, setLanguage] = useState('en');
  const [isLoading, setIsLoading] = useState(false);
  const [error, setError] = useState('');
  const [failedMessage, setFailedMessage] = useState('');
  const messageIdRef = useRef(0);
  const sendingRef = useRef(false);
  const endOfMessagesRef = useRef(null);
  const inputRef = useRef(null);
  const labels = COPY[getLanguageKey(language)];

  useEffect(() => {
    if (isOpen) inputRef.current?.focus();
  }, [isOpen]);

  useEffect(() => {
    endOfMessagesRef.current?.scrollIntoView?.({ behavior: 'smooth', block: 'end' });
  }, [messages, isLoading]);

  useEffect(() => {
    if (!isOpen) return undefined;
    const handleEscape = (event) => {
      if (event.key === 'Escape') setIsOpen(false);
    };
    window.addEventListener('keydown', handleEscape);
    return () => window.removeEventListener('keydown', handleEscape);
  }, [isOpen]);

  const sendMessage = async (message, appendUserMessage = true) => {
    const trimmedMessage = String(message || '').trim();
    if (!trimmedMessage || sendingRef.current) return;

    sendingRef.current = true;
    setIsLoading(true);
    setError('');
    if (appendUserMessage) {
      setMessages((current) => [
        ...current,
        { id: ++messageIdRef.current, role: 'user', text: trimmedMessage },
      ]);
      setInput('');
    }

    try {
      const requestBody = { message: trimmedMessage };
      if (context) requestBody.context = context;
      const response = await assistantApi.chat(requestBody);
      if (!response || typeof response.reply !== 'string') {
        throw new Error('The assistant returned an invalid response.');
      }

      setContext(response.context || null);
      const responseLanguageKey = getLanguageKey(
        response.language || language,
        trimmedMessage
      );
      if (response.language) setLanguage(responseLanguageKey);
      setFailedMessage('');
      setMessages((current) => [
        ...current,
        {
          id: ++messageIdRef.current,
          role: 'assistant',
          text: response.reply,
          languageKey: responseLanguageKey,
          products: Array.isArray(response.products) ? response.products : [],
          totalMatches: Number.isInteger(response.totalMatches) && response.totalMatches >= 0
            ? response.totalMatches
            : null,
        },
      ]);
    } catch (requestError) {
      setFailedMessage(trimmedMessage);
      setError(requestError?.message || 'Unable to reach DIKSHI. Please try again.');
    } finally {
      sendingRef.current = false;
      setIsLoading(false);
    }
  };

  const handleSubmit = (event) => {
    event.preventDefault();
    sendMessage(input);
  };

  const handleInputKeyDown = (event) => {
    if (event.key === 'Enter' && !event.shiftKey) {
      event.preventDefault();
      sendMessage(input);
    }
  };

  const handleTryProduct = (product) => {
    setIsOpen(false);
    onTryProduct(product);
  };

  const handleViewProduct = (product) => {
    setIsOpen(false);
    onViewProduct(product);
  };

  return (
    <>
      {!isOpen && (
        <button
          type="button"
          aria-label="Open DIKSHI assistant"
          aria-expanded={false}
          onClick={() => setIsOpen(true)}
          className="fixed bottom-5 right-5 z-40 flex items-center gap-2 rounded-full border border-[#E5BE69]/70 bg-[#091933] px-4 py-3 text-sm font-semibold text-white shadow-[0_12px_35px_rgba(9,25,51,0.35)] transition hover:-translate-y-0.5 hover:bg-[#10264A]"
        >
          <span aria-hidden="true" className="text-lg text-[#E5BE69]">✦</span>
          Ask DIKSHI
        </button>
      )}

      {isOpen && (
        <>
          <button
            type="button"
            aria-label={labels.close}
            onClick={() => setIsOpen(false)}
            className="fixed inset-0 z-[60] bg-[#050F21]/45 md:bg-transparent"
          />
          <aside
            role="dialog"
            aria-label="DIKSHI jewellery assistant"
            className="fixed inset-y-0 right-0 z-[70] flex w-full flex-col border-l border-[#C88E24]/30 bg-[#091933] text-white shadow-2xl sm:w-[420px]"
          >
            <header className="flex items-center justify-between border-b border-white/10 px-5 py-4">
              <div>
                <p className="font-semibold tracking-[0.08em] text-white">DIKSHI</p>
                <p className="mt-0.5 text-xs text-[#B7C3D7]">{labels.subtitle}</p>
              </div>
              <button
                type="button"
                aria-label={labels.close}
                onClick={() => setIsOpen(false)}
                className="rounded-full px-3 py-2 text-sm text-[#E5BE69] transition hover:bg-white/10"
              >
                ×
              </button>
            </header>

            <div className="flex-1 space-y-4 overflow-y-auto px-4 py-5">
              {messages.length === 0 && (
                <p className="max-w-[90%] rounded-2xl rounded-tl-sm bg-white/[0.08] px-4 py-3 text-sm leading-relaxed text-[#E4EAF3]">
                  {labels.intro}
                </p>
              )}
              {messages.map((message) => {
                const messageLabels = COPY[message.languageKey || getLanguageKey(language)];
                return (
                  <div
                    key={message.id}
                    className={`flex ${message.role === 'user' ? 'justify-end' : 'justify-start'}`}
                  >
                    <div
                      className={`max-w-[92%] rounded-2xl px-4 py-3 ${
                        message.role === 'user'
                          ? 'rounded-br-sm bg-[#C88E24] text-[#091933]'
                          : 'rounded-tl-sm bg-white/[0.08] text-[#E4EAF3]'
                      }`}
                    >
                      <p className="whitespace-pre-wrap break-words text-sm leading-relaxed">
                        {message.text}
                      </p>
                      {message.totalMatches > 0 && (
                        <p className="mt-2 text-xs text-[#B7C3D7]">
                          {messageLabels.resultCount(
                            message.products?.length || 0,
                            message.totalMatches
                          )}
                        </p>
                      )}
                      {message.products?.map((product) => (
                        <ProductCard
                          key={product.productId}
                          product={product}
                          labels={messageLabels}
                          onTryProduct={handleTryProduct}
                          onViewProduct={handleViewProduct}
                        />
                      ))}
                    </div>
                  </div>
                );
              })}
              {isLoading && (
                <p role="status" className="text-sm text-[#B7C3D7]">
                  {labels.loading}
                </p>
              )}
              <div ref={endOfMessagesRef} />
            </div>

            <div className="border-t border-white/10 px-4 py-4">
              {error && (
                <div role="alert" className="mb-3 rounded-lg border border-red-300/30 bg-red-400/10 px-3 py-2 text-sm text-red-100">
                  <p>{error}</p>
                  {failedMessage && (
                    <button
                      type="button"
                      disabled={isLoading}
                      onClick={() => sendMessage(failedMessage, false)}
                      className="mt-1 font-semibold underline underline-offset-2 disabled:opacity-50"
                    >
                      {labels.retry}
                    </button>
                  )}
                </div>
              )}
              <form onSubmit={handleSubmit} className="flex items-end gap-2">
                <textarea
                  ref={inputRef}
                  aria-label={labels.placeholder}
                  rows={1}
                  value={input}
                  onChange={(event) => setInput(event.target.value)}
                  onKeyDown={handleInputKeyDown}
                  placeholder={labels.placeholder}
                  disabled={isLoading}
                  className="max-h-32 min-h-11 flex-1 resize-y rounded-xl border border-white/15 bg-white/[0.06] px-3 py-3 text-sm text-white outline-none placeholder:text-[#94A3B8] focus:border-[#C88E24] disabled:opacity-60"
                />
                <button
                  type="submit"
                  disabled={isLoading || !input.trim()}
                  className="min-h-11 rounded-xl bg-[#C88E24] px-4 text-sm font-semibold text-[#091933] transition hover:bg-[#D9A63F] disabled:cursor-not-allowed disabled:opacity-50"
                >
                  {labels.send}
                </button>
              </form>
            </div>
          </aside>
        </>
      )}
    </>
  );
}
