import { IoMdMenu } from "react-icons/io";
import { IoMdArrowDropdown } from "react-icons/io";
import { Fragment, useState, useEffect } from "react";
import { Link, useLocation } from "react-router-dom";
import { PiSignInBold } from "react-icons/pi";
import { FaEnvelope, FaInfoCircle } from "react-icons/fa";
import { FaClock, FaEllipsisH, FaHome } from "react-icons/fa";

import { getProductCategories } from "../../services/products";




function isNavigationLinkActive(link, location) {
  if (link === "/") return location.pathname === "/" && !location.hash;
  if (link.startsWith("/#")) {
    const section = link.slice(2);
    return (location.pathname === "/" && location.hash === `#${section}`)
      || location.pathname === `/category/${section}`;
  }
  return location.pathname === link;
}

function CategorySkeletonList() {
  return (
    <>
      <span className="category-loading-status" role="status">
        Loading categories
      </span>
      {Array.from({ length: 3 }, (_, index) => (
        <span
          className="category-skeleton-row"
          aria-hidden="true"
          key={index}
        >
          <span className="category-skeleton-shimmer" />
        </span>
      ))}
    </>
  );
}

function BomHeader() {
  const location = useLocation();
  const isAuthPage = location.pathname === "/login";
  const [visibleCollections, setVisibleCollections] = useState([]);
  const rootCategories = visibleCollections.filter((category) => category.parentId == null);
  const primaryCategories = rootCategories.slice(0, 3);
  const overflowCategories = rootCategories.slice(3);
  const navLinks = [
    { title: "Home", link: "/" },
    ...primaryCategories.map((category) => ({
      title: category.name,
      link: `/category/${category.slug}`,
      category,
    })),
    { title: "About", link: "/about" },
    { title: "Contact", link: "/contact" },
  ];

  const [isCategoriesLoading, setIsCategoriesLoading] = useState(true);
  const [isCategoryOpen, setIsCategoryOpen] = useState(false);
  const [isMoreOpen, setIsMoreOpen] = useState(false);
  const [openDesktopMenu, setOpenDesktopMenu] = useState(null);
  const [openMobileCategory, setOpenMobileCategory] = useState(null);
  const [isMobileNavVisible, setIsMobileNavVisible] = useState(true);

  useEffect(() => {
    const controller = new AbortController();

    const fetchCategories = async () => {
      try {
        const items = await getProductCategories({ signal: controller.signal });
        if (!controller.signal.aborted) setVisibleCollections(items);
      } catch (error) {
        if (error.name !== "AbortError") {
          console.error("Error fetching categories", error);
        }
      } finally {
        if (!controller.signal.aborted) setIsCategoriesLoading(false);
      }
    };

    fetchCategories();
    return () => controller.abort();
  }, []);

  useEffect(() => {
    let lastScrollY = window.scrollY;

    function handleScroll() {
      const currentScrollY = window.scrollY;

      if (isMoreOpen || currentScrollY <= 8 || currentScrollY < lastScrollY - 4) {
        setIsMobileNavVisible(true);
      } else if (currentScrollY > lastScrollY + 4) {
        setIsMobileNavVisible(false);
      }

      lastScrollY = currentScrollY;
    }

    window.addEventListener("scroll", handleScroll, { passive: true });
    return () => window.removeEventListener("scroll", handleScroll);
  }, [isMoreOpen]);

  const mobileLinks = [
    { title: "Home", link: "/", icon: <FaHome /> },
    ...primaryCategories.map((category) => ({
      title: category.name,
      category,
      icon: <FaClock aria-hidden="true" />,
    })),
  ];
  return (
    <div className="bottom-header">
      <div className="container">
        <nav className="nav">
          <div className="category-nav">
            <button
              type="button"
              className="category-btn"
              onClick={() => setIsCategoryOpen(!isCategoryOpen)}
              aria-expanded={isCategoryOpen}
              aria-controls="category-list"
            >
              <IoMdMenu />
              <p>Browse category</p>
              <IoMdArrowDropdown />
            </button>
            <div
              id="category-list"
              className={`category-nav-list ${isCategoryOpen ? "active" : ""}`}
              aria-busy={isCategoriesLoading}
            >
              {isCategoriesLoading ? (
                <CategorySkeletonList />
              ) : (
                visibleCollections.filter((category) => category.parentId == null).map((category) => (
                  <div className="category-nav-group" key={category.slug}>
                    <Link
                      to={`/category/${category.slug}`}
                      onClick={() => setIsCategoryOpen(false)}
                    >
                      {category.name}
                    </Link>
                    {(category.children || []).map((child) => (
                      <Link
                        className="category-nav-audience"
                        to={`/category/${child.slug}`}
                        key={child.slug}
                        onClick={() => setIsCategoryOpen(false)}
                      >
                        {child.name}
                      </Link>
                    ))}
                  </div>
                ))
              )}
            </div>
          </div>
          <nav
            id="main-navigation-links"
            className="nav-links"
            aria-label="Main navigation"
          >
              {navLinks.map((item) => (
                <li
                  className={`${isNavigationLinkActive(item.link, location) ? "active" : ""}${item.category ? " nav-link-dropdown" : ""}${openDesktopMenu === item.category?.slug ? " is-open" : ""}`}
                  key={item.link}
                >
                  <Link to={item.link} onClick={() => setOpenDesktopMenu(null)}>{item.title}</Link>
                  {item.category && (
                    <>
                      <button
                        className="nav-dropdown-toggle"
                        type="button"
                        aria-label={`Browse ${item.title} by audience`}
                        aria-expanded={openDesktopMenu === item.category.slug}
                        aria-controls={`desktop-audience-${item.category.slug}`}
                        onClick={() => setOpenDesktopMenu((current) => current === item.category.slug ? null : item.category.slug)}
                      >
                        <IoMdArrowDropdown aria-hidden="true" />
                      </button>
                      <div className="nav-dropdown-menu" id={`desktop-audience-${item.category.slug}`}>
                        {(item.category.children || []).map((child) => (
                          <Link
                            key={child.slug}
                            to={`/category/${child.slug}`}
                            onClick={() => setOpenDesktopMenu(null)}
                          >
                            {child.name}
                          </Link>
                        ))}
                      </div>
                    </>
                  )}
                </li>
              ))}
          </nav>
        </nav>
        <div className="sign-reds">
            <Link to="/login" aria-label="Login" title="Login">
            <PiSignInBold />
          </Link>
        </div>
      </div>
      {!isAuthPage && (
        <div className={`mobile-bottom-nav ${isMobileNavVisible || isMoreOpen || openMobileCategory ? "" : "hidden"}`}>
          {openMobileCategory && !isMoreOpen && (
            <div className="mobile-category-panel" id="mobile-category-panel">
          <h2>{openMobileCategory.name}</h2>
              <div className="mobile-category-options">
                <Link
                  to={`/category/${openMobileCategory.slug}`}
                  onClick={() => setOpenMobileCategory(null)}
                >
                  View collection
                </Link>
                {(openMobileCategory.children || []).map((child) => (
                  <Link
                    key={child.slug}
                    to={`/category/${child.slug}`}
                    onClick={() => setOpenMobileCategory(null)}
                  >
                    {child.name}
                  </Link>
                ))}
              </div>
            </div>
          )}
          {isMoreOpen && (
            <div className="mobile-more-panel" id="mobile-more-panel">
              {overflowCategories.length > 0 && (
                <>
                  <h2>More categories</h2>
                  <div className="mobile-more-categories">
                    {overflowCategories.map((category) => (
                      <Fragment key={category.slug}>
                        <Link
                          to={`/category/${category.slug}`}
                          onClick={() => setIsMoreOpen(false)}
                          className={location.pathname === `/category/${category.slug}` ? "active" : ""}
                        >
                          {category.name}
                        </Link>
                        {(category.children || []).map((child) => (
                          <Link
                            key={child.slug}
                            to={`/category/${child.slug}`}
                            onClick={() => setIsMoreOpen(false)}
                            className={location.pathname === `/category/${child.slug}` ? "active" : ""}
                          >
                            {child.name}
                          </Link>
                        ))}
                      </Fragment>
                    ))}
                  </div>
                </>
              )}
              <div className="mobile-more-links">
                <Link to="/about" onClick={() => setIsMoreOpen(false)} className={location.pathname === "/about" ? "active" : ""}>
                  <FaInfoCircle aria-hidden="true" />
                  <span>About</span>
                </Link>
                <Link to="/contact" onClick={() => setIsMoreOpen(false)} className={location.pathname === "/contact" ? "active" : ""}>
                  <FaEnvelope aria-hidden="true" />
                  <span>Contact</span>
                </Link>
                <Link to="/login" onClick={() => setIsMoreOpen(false)} className={location.pathname === "/login" ? "active" : ""}>
                  <PiSignInBold aria-hidden="true" />
                  <span>Login</span>
                </Link>
              </div>
            </div>
          )}
          <nav aria-label="Mobile navigation">
            {mobileLinks.map((item) => item.category ? (
              <button
                type="button"
                key={item.category.slug}
                className={!isMoreOpen && openMobileCategory?.slug === item.category.slug ? "active" : ""}
                aria-expanded={openMobileCategory?.slug === item.category.slug}
                aria-controls="mobile-category-panel"
                onClick={() => {
                  setOpenMobileCategory((current) => current?.slug === item.category.slug ? null : item.category);
                  setIsMoreOpen(false);
                  setIsMobileNavVisible(true);
                }}
              >
                {item.icon}
                <span>{item.title}</span>
              </button>
            ) : (
              <Link
                to={item.link}
                key={item.link}
                onClick={() => {
                  setIsMoreOpen(false);
                  setOpenMobileCategory(null);
                }}
                className={!isMoreOpen && isNavigationLinkActive(item.link, location) ? "active" : ""}
                aria-current={isNavigationLinkActive(item.link, location) ? "page" : undefined}
              >
                {item.icon}
                <span>{item.title}</span>
              </Link>
            ))}
            <button
              type="button"
              className={isMoreOpen ? "active" : ""}
              aria-expanded={isMoreOpen}
              aria-controls="mobile-more-panel"
              onClick={() => {
                setIsMoreOpen((open) => !open);
                setOpenMobileCategory(null);
                setIsMobileNavVisible(true);
              }}
            >
              <FaEllipsisH />
              <span>More</span>
            </button>
          </nav>
        </div>
      )}
    </div>
  );
}

export default BomHeader;
