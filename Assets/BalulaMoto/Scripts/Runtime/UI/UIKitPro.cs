// BALULA MOTO — UIKit Pro : navigation par boutons, onglets et pages.
//
// Remplace les listes défilantes (ScrollRect) des écrans Menu / Garage /
// Pause par des contrôles fixes, comme dans les grands jeux vidéo :
//   - TabBar : onglets segmentés, un seul visible à la fois ;
//   - lignes fixes de boutons (UIKit.Row) : grilles 2 colonnes sans défilement ;
//   - PagerBar : boutons ‹ › + indicateur « Page 1 / 3 » + points.
// Aucun de ces contrôles ne défile : chaque page tient entièrement à
// l'écran, on change de page avec un bouton, jamais en glissant.
using System;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;

namespace BalulaMoto.Runtime
{
    public static class UIKitPro
    {
        /// <summary>Barre d'onglets segmentés. L'onglet actif est jaune, les autres sombres.
        /// À placer dans un conteneur à liste verticale (VList) : la ligne s'étire sur toute la largeur.</summary>
        public static Button[] TabBar(Transform parent, string[] labels, int selected, UnityAction<int> onSelect, float height = 72f, int fontSize = 26)
        {
            RectTransform row = UIKit.Row(parent, height, 12f);
            Button[] buttons = new Button[labels.Length];
            for (int i = 0; i < labels.Length; i++)
            {
                int k = i;
                bool active = i == selected;
                Button b = UIKit.Button(row, labels[i], active ? UIKit.Accent : UIKit.PanelLight,
                    active ? Color.black : Color.white, fontSize, () => { if (onSelect != null) onSelect(k); });
                buttons[i] = b;
            }
            return buttons;
        }

        /// <summary>Barre de pagination : ‹  ● ○ ○  Page 1 / 3  › . Les flèches sont désactivées aux extrémités.</summary>
        public static void PagerBar(Transform parent, int page, int pageCount, UnityAction<int> onPage, float height = 76f)
        {
            if (pageCount < 1) pageCount = 1;
            page = Mathf.Clamp(page, 0, pageCount - 1);
            RectTransform row = UIKit.Row(parent, height, 12f);
            Button prev = UIKit.Button(row, "‹", UIKit.PanelLight, Color.white, 44, () => { if (onPage != null) onPage(Mathf.Max(0, page - 1)); });
            prev.interactable = page > 0;
            UIKit.Size(prev, height, 110f);
            string dots = "";
            for (int i = 0; i < pageCount; i++) dots += i == page ? "● " : "○ ";
            Text label = UIKit.Label(row, dots + "\nPage " + (page + 1) + " / " + pageCount, 22, UIKit.Text, TextAnchor.MiddleCenter, FontStyle.Bold);
            UIKit.Size(label, height);
            Button next = UIKit.Button(row, "›", UIKit.PanelLight, Color.white, 44, () => { if (onPage != null) onPage(Mathf.Min(pageCount - 1, page + 1)); });
            next.interactable = page < pageCount - 1;
            UIKit.Size(next, height, 110f);
        }

        /// <summary>Nombre de pages pour N éléments à M par page (au moins 1).</summary>
        public static int PageCount(int total, int perPage)
        {
            if (perPage <= 0) return 1;
            return Mathf.Max(1, (total + perPage - 1) / perPage);
        }

        /// <summary>Bouton de grille : texte centré, hauteur fixe, style sélectionné ou non.</summary>
        public static Button GridButton(Transform parent, string label, bool selected, int fontSize, UnityAction action)
        {
            Button b = UIKit.Button(parent, label, selected ? UIKit.Accent : UIKit.PanelLight,
                selected ? Color.black : Color.white, fontSize, action);
            Text t = b.GetComponentInChildren<Text>();
            if (t != null) t.alignment = TextAnchor.MiddleCenter;
            return b;
        }
    }
}
